using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverUltimator.App.Services;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform;
using DriverUltimator.Core.Search;

namespace DriverUltimator.App.ViewModels;

public enum FindStage
{
    /// <summary>The search box, then models and device drivers that match.</summary>
    Search,

    /// <summary>One model's drivers for one Windows version.</summary>
    Model,
}

/// <summary>
/// Find drivers for any PC model or device and save them to a folder. Nothing here installs: the
/// packages are checked like an install (checksum, signature) and left for the user to run.
/// </summary>
public sealed partial class FindViewModel : ObservableObject
{
    private const string SearchHeadline = "Find drivers for any PC or device";
    private const string SearchSupport =
        "Search by PC model, model number, device name or hardware ID. Drivers come from the maker's catalog or the Microsoft Update Catalog, pass the same checks as an install, and are saved to a folder for you to run.";

    private static readonly CultureInfo Culture = CultureInfo.CurrentCulture;

    private readonly DriverFinder _finder;
    private readonly PlatformServices _services;
    private readonly IAppLog _log;
    private readonly bool _isDemo;
    private readonly Func<bool> _isMainBusy;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _saveCts;
    private Task? _thisPcTask;
    private SystemInfo? _system;
    private string? _thisPcQuery;
    private ModelResultViewModel? _model;
    private string _context = string.Empty;
    private string? _customFolder;
    private bool _choosingOs;
    private bool _searched;
    private List<FoundDriverViewModel> _drivers = [];
    private List<object> _searchItems = [];

    public FindViewModel(PlatformServices services, DriverFinder finder, IAppLog log, bool isDemo, Func<bool> isMainBusy)
    {
        _services = services;
        _finder = finder;
        _log = log;
        _isDemo = isDemo;
        _isMainBusy = isMainBusy;
        Headline = SearchHeadline;
        Support = SearchSupport;
        UpdateFolder();
    }

    /// <summary>Opens a folder picker and returns the chosen path, or null. Set by the window.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    /// <summary>Opens a web page. Set by the window.</summary>
    public Func<Uri, Task>? OpenUrl { get; set; }

    public ObservableCollection<object> Items { get; } = [];

    public ObservableCollection<CatalogOs> OsOptions { get; } = [];

    public IReadOnlyList<string> Examples { get; } = ["EliteBook 840 G5", "Latitude 7420", "ThinkPad T480", "Intel AX201"];

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModelStage), nameof(ShowIntro), nameof(ShowList))]
    public partial FindStage Stage { get; set; }

    public bool IsModelStage => Stage == FindStage.Model;

    [ObservableProperty]
    public partial string Headline { get; set; }

    [ObservableProperty]
    public partial string Support { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowIntro), nameof(ShowList), nameof(ShowSaveSummary))]
    public partial bool IsWorking { get; set; }

    [ObservableProperty]
    public partial string? StatusText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasThisPc), nameof(ThisPcLinkText))]
    public partial string? ThisPcName { get; set; }

    public bool HasThisPc => ThisPcName is not null && _thisPcQuery is not null;

    public string ThisPcLinkText => $"Search for this PC: {ThisPcName}";

    [ObservableProperty]
    public partial CatalogOs? SelectedOs { get; set; }

    public bool HasOsOptions => OsOptions.Count > 0;

    /// <summary>Shown before the first search: examples and where to find a model number.</summary>
    public bool ShowIntro => Stage == FindStage.Search && !_searched && !IsWorking;

    public bool ShowList => Items.Count > 0;

    // ----- Saving -----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionText), nameof(SearchIsPrimary), nameof(CanChangeFolder))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand), nameof(SearchCommand), nameof(SearchThisPcCommand), nameof(SearchExampleCommand))]
    public partial bool IsSaving { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveFolderDisplay))]
    public partial string SaveFolder { get; set; } = string.Empty;

    /// <summary>The folder as people know it: "Downloads\Driver Ultimator\…" rather than the full profile path.</summary>
    public string SaveFolderDisplay => "Saves to " + Friendly(SaveFolder);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSaveSummary))]
    public partial string? SaveSummary { get; set; }

    public bool ShowSaveSummary => SaveSummary is not null && !IsWorking;

    [ObservableProperty]
    public partial bool SaveSummaryIsWarning { get; set; }

    [ObservableProperty]
    public partial bool CanOpenFolder { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionText), nameof(SearchIsPrimary))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    public partial int SelectedCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchIsPrimary))]
    public partial bool HasDrivers { get; set; }

    private long? _selectedBytes;

    /// <summary>"Download 7 drivers (1.2 GB)", or "Stop" while saving.</summary>
    public string ActionText
    {
        get
        {
            if (IsSaving)
            {
                return "Stop";
            }

            if (SelectedCount == 0)
            {
                return "Download";
            }

            var what = SelectedCount == 1 ? "Download 1 driver" : $"Download {SelectedCount.ToString(Culture)} drivers";
            return _selectedBytes is > 0 ? $"{what} ({FoundDriverViewModel.FormatSize(_selectedBytes)})" : what;
        }
    }

    /// <summary>Search leads until there is something to download; then Download does.</summary>
    public bool SearchIsPrimary => !HasDrivers || (SelectedCount == 0 && !IsSaving);

    public bool CanChangeFolder => !IsSaving;

    // ----- This PC -----

    /// <summary>Reads what this PC is, once, so it can be offered as a search.</summary>
    public Task EnsureThisPcAsync() => _thisPcTask ??= LoadThisPcAsync();

    private async Task LoadThisPcAsync()
    {
        try
        {
            _system = await Task.Run(() => _services.SystemInfo.GetAsync(CancellationToken.None));
            _thisPcQuery = FinderHelpers.ThisPcQuery(_system);
            ThisPcName = string.IsNullOrWhiteSpace(_system.Model) ? _thisPcQuery : _system.Model.Trim();
            OnPropertyChanged(nameof(HasThisPc));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Warn($"Could not read this PC's model for search: {ex.Message}");
        }
    }

    // ----- Search -----
    private bool CanSearch() => !IsSaving;

    [RelayCommand(CanExecute = nameof(CanSearch), AllowConcurrentExecutions = true)]
    private Task Search() => RunSearchAsync(Query, modelsOnly: false, openThisPc: false);

    [RelayCommand(CanExecute = nameof(CanSearch), AllowConcurrentExecutions = true)]
    private async Task SearchThisPc()
    {
        await EnsureThisPcAsync();
        if (_thisPcQuery is null)
        {
            return;
        }

        // By name first: HP names a board ID after the first model it lists (83B2 is "EliteBook 850 G5"),
        // so a search by name shows this PC's own name. The key is the fallback.
        Query = ThisPcName ?? _thisPcQuery;
        await RunSearchAsync(Query, modelsOnly: true, openThisPc: true);
    }

    [RelayCommand(CanExecute = nameof(CanSearch), AllowConcurrentExecutions = true)]
    private Task SearchExample(string example)
    {
        Query = example;
        return RunSearchAsync(example, modelsOnly: false, openThisPc: false);
    }

    /// <summary>Runs a search and waits for it, including opening this PC's model (used by screenshot mode).</summary>
    public Task SearchAsync(string text) => RunSearchAsync(text, modelsOnly: false, openThisPc: false);

    private async Task RunSearchAsync(string? text, bool modelsOnly, bool openThisPc)
    {
        if (IsSaving)
        {
            return;
        }

        var q = DriverFinder.Normalize(text);
        if (q.Length < DriverFinder.MinQueryLength)
        {
            SaveSummary = "Type at least 3 letters or numbers, like a model number or a device name.";
            SaveSummaryIsWarning = true;
            return;
        }

        var cts = StartLoad();
        ShowSearchStage(q);
        _searchItems = [];
        Items.Clear();
        SetDrivers([]);
        SaveSummary = null;
        IsWorking = true;
        StatusText = $"Searching for {q}";
        ModelResultViewModel? toOpen = null;
        try
        {
            var status = new Progress<string>(s =>
            {
                if (cts == _loadCts)
                {
                    StatusText = s;
                }
            });
            var result = modelsOnly
                ? await _finder.FindModelsAsync(q, status, cts.Token)
                : await _finder.SearchAsync(q, status, cts.Token);

            // This PC's name didn't find its catalog entry: look it up by the key its maker uses. If the
            // key finds nothing either, keep what the name found, so the page quotes what was searched.
            if (openThisPc && ThisPcModels(result.Models).Count == 0 && _thisPcQuery is { } key && !string.Equals(key, q, StringComparison.OrdinalIgnoreCase))
            {
                var byKey = await _finder.FindModelsAsync(key, status, cts.Token);
                if (byKey.Models.Count > 0)
                {
                    result = byKey;
                }
            }

            if (cts != _loadCts)
            {
                return;
            }

            _searched = true;
            ShowResults(result);
            toOpen = openThisPc ? PickThisPc() : null;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            if (cts == _loadCts)
            {
                IsWorking = false;
                StatusText = null;
                OnPropertyChanged(nameof(ShowIntro));
                OnPropertyChanged(nameof(ShowList));
            }
        }

        if (toOpen is not null)
        {
            await OpenModelAsync(toOpen);
        }
    }

    private ModelResultViewModel? PickThisPc()
    {
        var mine = _searchItems.OfType<ModelResultViewModel>().Where(m => m.IsThisPc).ToList();
        return mine.Count == 1 ? mine[0] : null;
    }

    /// <summary>
    /// The found models that are this PC. Makers reuse a board ID across sibling models (HP's 840 and
    /// 850 G5 share 83B2), so when several match, the one named like this PC wins.
    /// </summary>
    private HashSet<ModelMatch> ThisPcModels(IReadOnlyList<ModelMatch> models)
    {
        var mine = models.Where(m => FinderHelpers.IsThisPc(m, _thisPcQuery)).ToList();
        if (mine.Count > 1 && _system?.Model is { } model)
        {
            var named = mine.Where(m => m.Name.Contains(DriverFinder.Normalize(model), StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count > 0)
            {
                mine = named;
            }
        }

        return [.. mine];
    }

    private void ShowSearchStage(string query)
    {
        _model = null;
        Stage = FindStage.Search;
        Headline = SearchHeadline;
        Support = SearchSupport;
        OsOptions.Clear();
        OnPropertyChanged(nameof(HasOsOptions));
        _context = query;
        UpdateFolder();
    }

    private void ShowResults(FinderResult result)
    {
        var items = new List<object>();
        if (result.Models.Count > 0)
        {
            items.Add(new GroupHeaderViewModel("PC models", result.Models.Count, collapsible: false, expanded: true));
            var mine = ThisPcModels(result.Models);
            items.AddRange(result.Models.Select(m => new ModelResultViewModel(m, mine.Contains(m), r => _ = OpenModelAsync(r))));
        }

        var drivers = result.Drivers.Select(d => NewRow(d, selected: false)).ToList();
        if (drivers.Count > 0)
        {
            items.Add(new GroupHeaderViewModel("Device drivers", drivers.Count, collapsible: false, expanded: true));
            items.AddRange(drivers);
        }

        if (result.Models.Count == 0 && drivers.Count == 0)
        {
            items.Add(result.Sources.Count > 0 && result.Sources.All(s => !s.Succeeded)
                ? new FindNote("No catalog could be searched. Check your internet connection and try again.", IsWarning: true)
                : new FindNote($"Nothing matches \u201C{result.Query}\u201D. Check the model on the sticker under the PC or in Settings > System > About, or search for a device such as Intel AX201."));
        }

        items.Add(new SourcesFooterViewModel([.. result.Sources.Select(SearchLine)], "Sources searched"));
        _searchItems = items;
        ShowItems(items);
        SetDrivers(drivers);
    }

    private static SourceLine SearchLine(SourceReport report)
    {
        if (!report.Succeeded)
        {
            return new SourceLine($"{report.SourceName} could not be searched. {report.Error}", Failed: true);
        }

        var isDevices = report.SourceId == "mucatalog";
        var noun = isDevices ? (report.OfferCount == 1 ? "driver" : "drivers") : (report.OfferCount == 1 ? "model" : "models");
        return report.OfferCount == 0
            ? new SourceLine($"{report.SourceName} has no {(isDevices ? "drivers" : "models")} that match.", Failed: false)
            : new SourceLine($"{report.SourceName}: {report.OfferCount.ToString(Culture)} {noun} match.", Failed: false);
    }

    [RelayCommand]
    private void BackToResults()
    {
        if (IsSaving)
        {
            return;
        }

        // Forget the load as well as cancelling it: a catalog that answers anyway must not fill this page.
        _loadCts?.Cancel();
        _loadCts = null;
        IsWorking = false;
        StatusText = null;
        ShowSearchStage(Query);
        SaveSummary = null;
        ShowItems(_searchItems);
        SetDrivers([.. _searchItems.OfType<FoundDriverViewModel>()]);
    }

    // ----- One model -----

    /// <summary>Lists a model's drivers (used by screenshot mode to wait for the list).</summary>
    public Task OpenFirstModelAsync() =>
        _searchItems.OfType<ModelResultViewModel>().FirstOrDefault() is { } first ? OpenModelAsync(first) : Task.CompletedTask;

    private async Task OpenModelAsync(ModelResultViewModel model)
    {
        if (IsSaving || _finder.CatalogFor(model.Match) is not { } catalog)
        {
            return;
        }

        var cts = StartLoad();
        _model = model;
        Stage = FindStage.Model;
        Headline = model.Name;
        Support = model.IsThisPc
            ? $"This PC. From the {catalog.DisplayName}, {ModelResultViewModel.KeyLabel(model.Match.CatalogId)} {model.Match.Key}. Drivers are saved, not installed."
            : $"From the {catalog.DisplayName}, {ModelResultViewModel.KeyLabel(model.Match.CatalogId)} {model.Match.Key}. Drivers are saved, not installed: run them on a PC of this model.";
        _context = model.Name;
        UpdateFolder();
        SaveSummary = null;
        Items.Clear();
        SetDrivers([]);
        OsOptions.Clear();
        OnPropertyChanged(nameof(HasOsOptions));
        IsWorking = true;
        StatusText = $"Reading the {catalog.DisplayName}";
        try
        {
            var options = await catalog.GetOsOptionsAsync(model.Match, cts.Token);
            if (cts != _loadCts)
            {
                return;
            }

            if (options.Count == 0)
            {
                ShowItems([new FindNote($"{model.Match.Vendor} has no Windows driver list for this model. Search for its devices by name or hardware ID instead.")]);
                return;
            }

            _choosingOs = true;
            foreach (var option in options)
            {
                OsOptions.Add(option);
            }

            SelectedOs = FinderHelpers.PickOs(options, model.IsThisPc ? _system?.WindowsBuild : null);
            _choosingOs = false;
            OnPropertyChanged(nameof(HasOsOptions));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _log.Error($"Listing Windows versions for {model.Name} failed", ex);
            if (cts == _loadCts)
            {
                ShowItems([new FindNote($"The {catalog.DisplayName} could not be read. {ex.Message} Check your internet connection and try again.", IsWarning: true)]);
            }

            return;
        }
        finally
        {
            _choosingOs = false;
            if (cts == _loadCts)
            {
                IsWorking = false;
                StatusText = null;
            }
        }

        await LoadDriversAsync();
    }

    partial void OnSelectedOsChanged(CatalogOs? value)
    {
        if (!_choosingOs && !IsSaving && value is not null && Stage == FindStage.Model)
        {
            _ = LoadDriversAsync();
        }
    }

    private async Task LoadDriversAsync()
    {
        if (_model is not { } model || SelectedOs is not { } os || _finder.CatalogFor(model.Match) is not { } catalog)
        {
            return;
        }

        var cts = StartLoad();
        SaveSummary = null;
        Items.Clear();
        SetDrivers([]);
        IsWorking = true;
        StatusText = $"Listing drivers for {os.Display}";
        OnPropertyChanged(nameof(ShowList));
        try
        {
            var status = new Progress<string>(s =>
            {
                if (cts == _loadCts)
                {
                    StatusText = s;
                }
            });
            var offers = await catalog.GetDriversAsync(model.Match, os, status, cts.Token);
            if (cts != _loadCts)
            {
                return;
            }

            var drivers = offers.Where(o => !FirmwareNames.LooksLikeFirmware(o)).OrderBy(o => o.Category, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(o => o.Title, StringComparer.CurrentCultureIgnoreCase).Select(o => NewRow(o, selected: true)).ToList();
            var firmware = offers.Where(FirmwareNames.LooksLikeFirmware).OrderBy(o => o.Title, StringComparer.CurrentCultureIgnoreCase)
                .Select(o => NewRow(o, selected: false)).ToList();

            var items = new List<object>();
            if (drivers.Count > 0)
            {
                items.Add(new GroupHeaderViewModel("Drivers", drivers.Count, collapsible: false, expanded: true));
                items.AddRange(drivers);
            }

            if (firmware.Count > 0)
            {
                items.Add(new GroupHeaderViewModel("Firmware and BIOS", firmware.Count, collapsible: false, expanded: true));
                items.AddRange(firmware);
                items.Add(new FindNote("Firmware and BIOS updates are never selected for you. Install them only on this exact model, with the PC plugged in."));
            }

            if (items.Count == 0)
            {
                items.Add(new FindNote($"{model.Match.Vendor} lists no drivers for this model on {os.Display}. Try another Windows version."));
            }

            ShowItems(items);
            SetDrivers([.. drivers, .. firmware]);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _log.Error($"Listing drivers for {model.Name} on {os.Display} failed", ex);
            if (cts == _loadCts)
            {
                ShowItems([new FindNote($"The {catalog.DisplayName} could not be read. {ex.Message} Check your internet connection and try again.", IsWarning: true)]);
            }
        }
        finally
        {
            if (cts == _loadCts)
            {
                IsWorking = false;
                StatusText = null;
                OnPropertyChanged(nameof(ShowList));
            }
        }
    }

    // ----- Selection -----
    private FoundDriverViewModel NewRow(DriverOffer offer, bool selected) => new(offer, selected, RecountSelection) { OpenUrl = OpenUrl };

    private void SetDrivers(List<FoundDriverViewModel> drivers)
    {
        _drivers = drivers;
        HasDrivers = drivers.Count > 0;
        RecountSelection();
    }

    private void RecountSelection()
    {
        var selected = _drivers.Where(d => d.IsSelected).ToList();
        _selectedBytes = selected.All(d => d.Offer.Download?.SizeBytes is > 0) ? selected.Sum(d => d.Offer.Download!.SizeBytes!.Value) : null;
        SelectedCount = selected.Count;
        OnPropertyChanged(nameof(ActionText));
    }

    [RelayCommand]
    private void SelectAllDrivers()
    {
        foreach (var row in _drivers.Where(d => !FirmwareNames.LooksLikeFirmware(d.Offer)))
        {
            row.IsSelected = true;
        }
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var row in _drivers)
        {
            row.IsSelected = false;
        }
    }

    // ----- Download -----
    private bool CanDownload() => IsSaving || SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(CanDownload), AllowConcurrentExecutions = true)]
    private async Task Download()
    {
        if (IsSaving)
        {
            // Say so before cancelling: a download can end inside Cancel(), and its summary must win.
            SaveSummary = "Stopping";
            SaveSummaryIsWarning = false;
            _saveCts?.Cancel();
            return;
        }

        if (_isMainBusy())
        {
            SaveSummary = "Wait for the scan or install on This PC to finish, then download.";
            SaveSummaryIsWarning = true;
            return;
        }

        var rows = _drivers.Where(d => d.IsSelected).ToList();
        if (rows.Count == 0)
        {
            return;
        }

        var folder = SaveFolder;
        var map = rows.ToDictionary<FoundDriverViewModel, DriverOffer>(r => r.Offer, ReferenceEqualityComparer.Instance);
        var cts = _saveCts = new CancellationTokenSource();
        IsSaving = true;
        foreach (var row in _drivers)
        {
            row.CanSelect = false;
        }

        foreach (var row in rows)
        {
            row.MarkWaiting();
        }

        SaveSummaryIsWarning = false;
        SaveSummary = rows.Count == 1 ? "Downloading 1 driver" : $"Downloading {rows.Count.ToString(Culture)} drivers";
        var progress = new Progress<(DriverOffer Offer, double? Fraction)>(p =>
        {
            if (map.TryGetValue(p.Offer, out var row))
            {
                row.MarkProgress(p.Fraction);
            }
        });
        var completed = new Progress<SavedDriver>(s =>
        {
            if (map.TryGetValue(s.Offer, out var row))
            {
                row.MarkResult(s);
            }
        });

        var saver = _services.CreateDriverSaver();
        try
        {
            var results = await saver.SaveAsync([.. rows.Select(r => r.Offer)], _isDemo ? DemoFolder() : folder, progress, completed, cts.Token);
            foreach (var result in results)
            {
                map[result.Offer].MarkResult(result);
            }

            var saved = results.Count(r => r.Succeeded);
            SaveSummaryIsWarning = saved < results.Count;
            SaveSummary = saved == results.Count
                ? $"Saved {Count(saved)} to {Friendly(folder)}."
                : saved == 0
                    ? "No drivers were saved. Each one says why."
                    : $"Saved {saved.ToString(Culture)} of {Count(results.Count)} to {Friendly(folder)}. The others say why they weren't saved.";
            if (_isDemo)
            {
                SaveSummary += " This is demo mode, so nothing was downloaded.";
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            SaveSummary = "Stopped. Drivers saved before you stopped are in the folder.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error($"Could not create {folder}", ex);
            SaveSummaryIsWarning = true;
            SaveSummary = $"The folder {Friendly(folder)} couldn't be created. Choose another folder.";
        }
        finally
        {
            foreach (var row in rows)
            {
                row.ClearStatus();
            }

            foreach (var row in _drivers)
            {
                row.CanSelect = true;
            }

            IsSaving = false;
            CanOpenFolder = !_isDemo && Directory.Exists(folder);
        }
    }

    [RelayCommand]
    private async Task ChangeFolder()
    {
        if (PickFolder is null || IsSaving)
        {
            return;
        }

        if (await PickFolder() is { Length: > 0 } picked)
        {
            _customFolder = picked;
            UpdateFolder();
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (Directory.Exists(SaveFolder))
        {
            SystemActions.OpenFolder(SaveFolder, _log);
        }
    }

    /// <summary>Stops any search and download, for example when the window closes.</summary>
    public void CancelAll()
    {
        _loadCts?.Cancel();
        _saveCts?.Cancel();
    }

    // ----- Helpers -----
    private CancellationTokenSource StartLoad()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        return _loadCts;
    }

    private void ShowItems(IEnumerable<object> items)
    {
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowIntro));
    }

    private void UpdateFolder()
    {
        CanOpenFolder = false;
        SaveFolder = _customFolder ?? Path.Combine(DownloadsFolder(), "Driver Ultimator", FinderHelpers.FolderNameFor(_context.Length == 0 ? null : _context));
    }

    private static string DownloadsFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>Demo downloads write nothing, but the folder is still created, so keep it out of Downloads.</summary>
    private static string DemoFolder() => Path.Combine(Path.GetTempPath(), "Driver Ultimator demo");

    private static string Friendly(string path)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(profile + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? path[(profile.Length + 1)..]
            : path;
    }

    private static string Count(int n) => n == 1 ? "1 driver" : $"{n.ToString(Culture)} drivers";
}
