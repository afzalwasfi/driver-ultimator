using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverUltimator.App.Controls;
using DriverUltimator.App.Services;
using DriverUltimator.App.Settings;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform;

namespace DriverUltimator.App.ViewModels;

public enum AppPhase
{
    /// <summary>Driver checks can't run on this system; the reason is in the error banner.</summary>
    Unavailable,

    /// <summary>First run: nothing scanned yet.</summary>
    Ready,
    Scanning,
    Results,
    Installing,
    Done,
}

public sealed record LegendItem(StatusTone Tone, string Text);

public sealed partial class MainViewModel : ObservableObject
{
    private static readonly CultureInfo Culture = CultureInfo.CurrentCulture;

    private readonly PlatformServices? _services;
    private readonly IAppLog _log;
    private readonly SettingsStore _settingsStore;
    private readonly bool _isDemo;
    private AppSettings _settings;
    private CancellationTokenSource? _cts;
    private ScanResult? _lastScan;
    private List<DriverRowViewModel> _missing = [];
    private List<DriverRowViewModel> _updates = [];
    private List<DriverRowViewModel> _standalone = [];
    private List<DriverRowViewModel> _upToDate = [];
    private List<DriverRowViewModel> _installRows = [];
    private Dictionary<DriverOffer, DriverRowViewModel> _installMap = new(ReferenceEqualityComparer.Instance);
    private bool _upToDateExpanded;
    private string? _lastInstallStatus;

    /// <summary>The user chose "Stop after this driver" during the current install.</summary>
    private bool _stopRequested;

    public MainViewModel(PlatformServices? services, Exception? startupError, IAppLog log, SettingsStore settingsStore, bool isDemo)
    {
        _services = services;
        _log = log;
        _settingsStore = settingsStore;
        _isDemo = isDemo;
        _settings = settingsStore.Load();
        _reduceMotion = _settings.ReduceMotion ?? SystemActions.OsPrefersReducedMotion();

        VersionText = "Version " + (typeof(MainViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "1.0.0");
        ShowRestorePointOption = services?.RestorePoints.IsSupported == true;

        if (services is null)
        {
            ShowUnavailable(startupError);
        }
        else
        {
            ShowReady();
            UpdateElevationBanner();
            MachineText = isDemo ? "Sample PC (demo mode)" : services.PlatformName;
            if (services.Finder is { IsAvailable: true } finder)
            {
                Find = new FindViewModel(services, finder, log, isDemo, () => IsBusy);
            }
        }
    }

    // ----- Pages: This PC and Find drivers -----

    /// <summary>Search by model or device. Null where search isn't offered (Linux).</summary>
    public FindViewModel? Find { get; }

    public bool ShowFindButton => Find is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHome), nameof(ShowElevationBannerHere))]
    public partial bool IsFindOpen { get; set; }

    public bool ShowHome => !IsFindOpen;

    [RelayCommand]
    private void ShowFind()
    {
        if (Find is null)
        {
            return;
        }

        IsFindOpen = true;
        _ = Find.EnsureThisPcAsync();
    }

    [RelayCommand]
    private void ShowThisPc() => IsFindOpen = false;

    /// <summary>Esc: closes settings, else leaves Find drivers.</summary>
    [RelayCommand]
    private void CloseOverlay()
    {
        if (IsSettingsOpen)
        {
            IsSettingsOpen = false;
        }
        else if (IsFindOpen)
        {
            IsFindOpen = false;
        }
    }

    /// <summary>Opens a web or file URL. Set by the window.</summary>
    public Func<Uri, Task>? OpenUrl { get; set; }

    /// <summary>Raised after each install progress report is applied (used by screenshot mode).</summary>
    public event Action? InstallProgressed;

    public ObservableCollection<object> Items { get; } = [];

    public ObservableCollection<LegendItem> Legend { get; } = [];

    // ----- Hero -----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(ShowStrip), nameof(ShowList), nameof(IsSweeping), nameof(CanOpenSettingsActions))]
    public partial AppPhase Phase { get; set; }

    [ObservableProperty]
    public partial string Headline { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Support { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStepText))]
    public partial string? StepText { get; set; }

    public bool HasStepText => !string.IsNullOrEmpty(StepText);

    [ObservableProperty]
    public partial bool IsProgressVisible { get; set; }

    [ObservableProperty]
    public partial double OverallProgress { get; set; }

    [ObservableProperty]
    public partial string PrimaryText { get; set; } = "Scan now";

    [ObservableProperty]
    public partial bool PrimaryIsAccent { get; set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrimaryCommand))]
    public partial bool IsPrimaryEnabled { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSecondary))]
    public partial string? SecondaryText { get; set; }

    public bool HasSecondary => SecondaryText is not null;

    [ObservableProperty]
    public partial IReadOnlyList<StatusTone>? StripContacts { get; set; }

    [ObservableProperty]
    public partial string StripSummary { get; set; } = "No devices checked yet";

    [ObservableProperty]
    public partial string MachineText { get; set; } = string.Empty;

    public bool IsBusy => Phase is AppPhase.Scanning or AppPhase.Installing;

    public bool ShowStrip => Phase != AppPhase.Unavailable;

    public bool IsSweeping => Phase == AppPhase.Scanning && StripContacts is null;

    public bool ShowList => Phase is AppPhase.Results or AppPhase.Installing or AppPhase.Done;

    // ----- Banners -----

    /// <summary>Installing would need rights this process lacks. The banner shows only while that matters.</summary>
    private bool _elevationNeeded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowElevationBannerHere))]
    public partial bool ShowElevationBanner { get; set; }

    /// <summary>Downloading found drivers needs no rights, so the banner stays on This PC.</summary>
    public bool ShowElevationBannerHere => ShowElevationBanner && !IsFindOpen;

    [ObservableProperty]
    public partial string ElevationText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanRelaunchElevated { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorTitle { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => ErrorTitle is not null;

    [ObservableProperty]
    public partial bool ShowRestartConfirm { get; set; }

    // ----- Settings -----
    [ObservableProperty]
    public partial bool IsSettingsOpen { get; set; }

    public string VersionText { get; }

    public bool ShowRestorePointOption { get; }

    public bool CanOpenSettingsActions => true;

    public ThemePreference Theme => _settings.Theme;

    public bool ThemeIsSystem
    {
        get => _settings.Theme == ThemePreference.System;
        set { if (value) { SetTheme(ThemePreference.System); } }
    }

    public bool ThemeIsLight
    {
        get => _settings.Theme == ThemePreference.Light;
        set { if (value) { SetTheme(ThemePreference.Light); } }
    }

    public bool ThemeIsDark
    {
        get => _settings.Theme == ThemePreference.Dark;
        set { if (value) { SetTheme(ThemePreference.Dark); } }
    }

    public event Action<ThemePreference>? ThemeChanged;

    public bool CreateRestorePoint
    {
        get => _settings.CreateRestorePoint;
        set
        {
            if (value != _settings.CreateRestorePoint)
            {
                Save(_settings with { CreateRestorePoint = value });
                OnPropertyChanged();
            }
        }
    }

    public bool IncludeFirmware
    {
        get => _settings.IncludeFirmware;
        set
        {
            if (value != _settings.IncludeFirmware)
            {
                Save(_settings with { IncludeFirmware = value });
                OnPropertyChanged();
                if (Phase == AppPhase.Results)
                {
                    ShowResults();
                }
            }
        }
    }

    private bool _reduceMotion;

    public bool ReduceMotion
    {
        get => _reduceMotion;
        set
        {
            if (SetProperty(ref _reduceMotion, value))
            {
                Save(_settings with { ReduceMotion = value });
            }
        }
    }

    // ----- Startup states -----
    private void ShowUnavailable(Exception? error)
    {
        Phase = AppPhase.Unavailable;
        var os = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : "this system";
        Headline = "Driver checks can't run here yet";
        Support = "Nothing was changed on this PC. You can still try the app with sample data.";
        PrimaryText = "Scan now";
        IsPrimaryEnabled = false;
        SecondaryText = null;
        MachineText = string.Empty;
        ErrorTitle = $"This build can't read drivers on {os}";
        ErrorMessage = "To explore the app with sample data, start it with --demo. The log has the technical details.";
        _log.Info($"Unavailable: {error?.Message}");
    }

    private void ShowReady()
    {
        Phase = AppPhase.Ready;
        Headline = "Check this PC's drivers";
        Support = "Driver Ultimator compares every device with its maker's official catalog. Nothing is installed until you choose.";
        StepText = null;
        IsProgressVisible = false;
        PrimaryText = "Scan now";
        PrimaryIsAccent = true;
        IsPrimaryEnabled = true;
        SecondaryText = null;
        StripContacts = null;
        StripSummary = "No devices checked yet";
        Legend.Clear();
        Items.Clear();
    }

    private void UpdateElevationBanner()
    {
        if (_services is null)
        {
            return;
        }

        if (OperatingSystem.IsWindows() && !_services.Elevation.IsElevated)
        {
            _elevationNeeded = true;
            ShowElevationBanner = true;
            CanRelaunchElevated = true;
            ElevationText = "You can scan now. Installing needs this app to run as administrator.";
        }
        else if (!_services.Elevation.CanInstall)
        {
            _elevationNeeded = true;
            ShowElevationBanner = true;
            CanRelaunchElevated = false;
            ElevationText = "Install polkit (pkexec) so Driver Ultimator can ask for your password when it installs.";
        }
    }

    /// <summary>Reads the machine name for the header without waiting on a scan.</summary>
    public async Task LoadMachineAsync()
    {
        if (_services is null || _isDemo)
        {
            return;
        }

        try
        {
            var system = await Task.Run(() => _services.SystemInfo.GetAsync(CancellationToken.None));
            MachineText = DescribeMachine(system);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Warn($"Could not read system details: {ex.Message}");
        }
    }

    private static string DescribeMachine(SystemInfo system)
    {
        var model = string.IsNullOrWhiteSpace(system.Model) ? system.Manufacturer : system.Model;
        var os = system.WindowsDisplayVersion is { } v ? $"{system.OsName} {v}" : system.OsName;
        return string.IsNullOrWhiteSpace(model) ? os : $"{model}, {os}";
    }

    // ----- Commands -----
    [RelayCommand(CanExecute = nameof(IsPrimaryEnabled))]
    private void Primary()
    {
        switch (Phase)
        {
            case AppPhase.Ready:
                _ = ScanAsync();
                break;
            case AppPhase.Results when SelectedRows().Any():
                _ = InstallAsync();
                break;
            case AppPhase.Results:
                _ = ScanAsync();
                break;
            case AppPhase.Scanning:
            case AppPhase.Installing:
                Cancel();
                break;
            case AppPhase.Done when _installRows.Any(r => r.NeedsRestart):
                ShowRestartConfirm = true;
                break;
            case AppPhase.Done:
                _ = ScanAsync();
                break;
            default:
                break;
        }
    }

    [RelayCommand]
    private void Secondary()
    {
        if (Phase is AppPhase.Results or AppPhase.Done)
        {
            _ = ScanAsync();
        }
    }

    [RelayCommand]
    private void ScanShortcut()
    {
        if (!IsFindOpen && Phase is AppPhase.Ready or AppPhase.Results or AppPhase.Done)
        {
            _ = ScanAsync();
        }
    }

    [RelayCommand]
    private void InstallShortcut()
    {
        if (!IsFindOpen && Phase == AppPhase.Results && SelectedRows().Any())
        {
            _ = InstallAsync();
        }
    }

    /// <summary>Stops a scan, or stops installing after the current driver.</summary>
    public void RequestStop() => Cancel();

    private void Cancel()
    {
        if (_cts is { IsCancellationRequested: false } cts)
        {
            // Change the button before cancelling: work can finish inside Cancel(), and its state must win.
            if (Phase == AppPhase.Installing)
            {
                _stopRequested = true;
                PrimaryText = "Stopping after this driver";
                IsPrimaryEnabled = false;
            }

            cts.Cancel();
        }
    }

    [RelayCommand]
    private void DismissError()
    {
        ErrorTitle = null;
        ErrorMessage = null;
    }

    [RelayCommand]
    private void RelaunchElevated()
    {
        if (_services is null)
        {
            return;
        }

        if (_services.Elevation.TryRelaunchElevated(["--autoscan"]))
        {
            _log.Info("Relaunched as administrator; closing this instance");
            RequestClose?.Invoke();
        }
        else
        {
            ShowError("Still running without administrator rights", "Windows did not start the app as administrator. Choose Yes when Windows asks, or right-click Driver Ultimator and choose Run as administrator.");
        }
    }

    public event Action? RequestClose;

    [RelayCommand]
    private void ConfirmRestart()
    {
        ShowRestartConfirm = false;
        if (_isDemo || Program.Options.IsScreenshot)
        {
            Support = "This is demo mode, so your PC was not restarted.";
            return;
        }

        if (!SystemActions.RestartComputer(_log))
        {
            ShowError("Your PC did not restart", "Restart it from the Start menu to finish installing.");
        }
    }

    [RelayCommand]
    private void CancelRestart() => ShowRestartConfirm = false;

    [RelayCommand]
    private void ToggleSettings() => IsSettingsOpen = !IsSettingsOpen;

    [RelayCommand]
    private void CloseSettings() => IsSettingsOpen = false;

    [RelayCommand]
    private void OpenLogFolder() => SystemActions.OpenFolder(AppPaths.LogDirectory, _log);

    [RelayCommand]
    private async Task OpenProjectPage()
    {
        if (OpenUrl is not null)
        {
            await OpenUrl(new Uri("https://github.com/afzalwasfi/driver-ultimator"));
        }
    }

    // ----- Scan -----
    public async Task ScanAsync()
    {
        if (_services is null || IsBusy)
        {
            return;
        }

        DismissError();
        ShowRestartConfirm = false;
        foreach (var row in _installRows)
        {
            row.EndInstallMode();
        }

        _installRows = [];
        using var cts = new CancellationTokenSource();
        _cts = cts;
        Phase = AppPhase.Scanning;
        Headline = "Checking your drivers";
        Support = "Each device is compared with its maker's official catalog. You can keep using your PC while this runs.";
        StepText = "Starting";
        IsProgressVisible = false;
        PrimaryText = "Cancel";
        PrimaryIsAccent = false;
        IsPrimaryEnabled = true;
        SecondaryText = null;
        StripContacts = null;
        OnPropertyChanged(nameof(IsSweeping));
        StripSummary = "Checking devices";
        Legend.Clear();
        Items.Clear();

        var progress = new Progress<string>(s => StepText = s);
        var engine = _services.CreateScanEngine();
        try
        {
            var result = await Task.Run(() => engine.ScanAsync(progress, cts.Token), cts.Token);
            _lastScan = result;
            MachineText = _isDemo ? $"{DescribeMachine(result.System)} (demo mode)" : DescribeMachine(result.System);
            BuildRows(result);
            ShowResults();
        }
        catch (OperationCanceledException)
        {
            _log.Info("Scan cancelled");
            RestoreAfterStop();
            Support = "Scan cancelled. Nothing was changed.";
        }
        catch (Exception ex)
        {
            _log.Error("Scan failed", ex);
            RestoreAfterStop();
            ShowError("The scan stopped before it finished", $"{ex.Message} Check your internet connection, then scan again.");
        }
        finally
        {
            _cts = null;
        }
    }

    private void RestoreAfterStop()
    {
        if (_lastScan is not null)
        {
            ShowResults();
        }
        else
        {
            ShowReady();
        }
    }

    private void BuildRows(ScanResult result)
    {
        var open = OpenUrl is null ? null : new Func<Uri, Task>(u => OpenUrl(u));
        _missing = [.. result.Devices.Where(d => d.Status is DriverStatus.MissingWithFix or DriverStatus.MissingNoFix)
            .OrderBy(d => d.Status == DriverStatus.MissingNoFix ? 1 : 0)
            .Select(d => Track(new DriverRowViewModel(d, open)))];
        _updates = [.. result.Devices.Where(d => d.Status == DriverStatus.UpdateAvailable).Select(d => Track(new DriverRowViewModel(d, open)))];
        _standalone = [.. result.StandaloneOffers.Select(o => Track(new DriverRowViewModel(o, open)))];
        _upToDate = [.. result.Devices.Where(d => d.Status == DriverStatus.UpToDate).Select(d => new DriverRowViewModel(d, open))];
        _upToDateExpanded = false;
    }

    private DriverRowViewModel Track(DriverRowViewModel row)
    {
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DriverRowViewModel.IsSelected) && Phase == AppPhase.Results)
            {
                UpdatePrimaryForResults();
            }
        };
        return row;
    }

    private IEnumerable<DriverRowViewModel> VisibleStandalone() =>
        _standalone.Where(r => !r.IsFirmware || _settings.IncludeFirmware);

    private IEnumerable<DriverRowViewModel> SelectedRows() =>
        _missing.Concat(_updates).Concat(VisibleStandalone()).Where(r => r.HasOffer && r.IsSelected);

    private void ShowResults()
    {
        if (_lastScan is null)
        {
            ShowReady();
            return;
        }

        Phase = AppPhase.Results;
        StepText = null;
        IsProgressVisible = false;

        var standalone = VisibleStandalone().ToList();
        var missing = _missing.Count;
        var updates = _updates.Count + standalone.Count;
        var attention = missing + updates;
        var checkedAt = _lastScan.CompletedAt.ToLocalTime().ToString("t", Culture);

        Headline = attention switch
        {
            0 => "Your drivers are up to date",
            1 => "1 driver needs attention",
            _ => $"{attention} drivers need attention",
        };

        // Counts live in the legend beside the strip; the sentence says what was done.
        var devices = _lastScan.Devices.Count;
        Support = attention == 0
            ? devices == 1
                ? $"The 1 device checked has the newest driver its maker publishes. Checked at {checkedAt}."
                : $"All {devices.ToString(Culture)} devices have the newest driver their makers publish. Checked at {checkedAt}."
            : $"Checked {Plural(devices, "device", "devices")} against official sources at {checkedAt}. Review the list, then install.";

        // Strip and legend
        var contacts = new List<StatusTone>();
        contacts.AddRange(_missing.Select(_ => StatusTone.Missing));
        contacts.AddRange(Enumerable.Repeat(StatusTone.Update, updates));
        contacts.AddRange(_upToDate.Select(_ => StatusTone.UpToDate));
        StripContacts = contacts;
        OnPropertyChanged(nameof(IsSweeping));
        Legend.Clear();
        if (missing > 0)
        {
            Legend.Add(new LegendItem(StatusTone.Missing, Plural(missing, "missing driver", "missing drivers")));
        }

        if (updates > 0)
        {
            Legend.Add(new LegendItem(StatusTone.Update, Plural(updates, "update", "updates")));
        }

        Legend.Add(new LegendItem(StatusTone.UpToDate, $"{_upToDate.Count} up to date"));
        StripSummary = $"{contacts.Count} items checked: " + string.Join(", ", Legend.Select(l => l.Text));

        RebuildResultItems();
        UpdatePrimaryForResults();
    }

    private void UpdatePrimaryForResults()
    {
        var selected = SelectedRows().Count();
        var any = _missing.Concat(_updates).Concat(VisibleStandalone()).Any(r => r.HasOffer);

        // Nothing to install means nothing needs administrator rights, so the banner would only be noise.
        ShowElevationBanner = _elevationNeeded && any;
        IsPrimaryEnabled = true;
        PrimaryIsAccent = true;
        if (selected > 0)
        {
            PrimaryText = selected == 1 ? "Install 1 update" : $"Install {selected} updates";
            SecondaryText = "Scan again";
        }
        else if (any)
        {
            PrimaryText = "Select updates to install";
            IsPrimaryEnabled = false;
            SecondaryText = "Scan again";
        }
        else
        {
            PrimaryText = "Scan again";
            SecondaryText = null;
        }
    }

    private void RebuildResultItems()
    {
        Items.Clear();
        if (_missing.Count > 0)
        {
            Items.Add(new GroupHeaderViewModel("Missing drivers", _missing.Count, false, true));
            AddRange(_missing);
        }

        if (_updates.Count > 0)
        {
            Items.Add(new GroupHeaderViewModel("Updates available", _updates.Count, false, true));
            AddRange(_updates);
        }

        var standalone = VisibleStandalone().ToList();
        if (standalone.Count > 0)
        {
            Items.Add(new GroupHeaderViewModel("Firmware and system updates", standalone.Count, false, true));
            AddRange(standalone);
        }

        if (_upToDate.Count > 0)
        {
            Items.Add(new GroupHeaderViewModel("Up to date", _upToDate.Count, true, _upToDateExpanded, h =>
            {
                _upToDateExpanded = h.IsExpanded;
                var index = Items.IndexOf(h);
                if (h.IsExpanded)
                {
                    for (var i = 0; i < _upToDate.Count; i++)
                    {
                        Items.Insert(index + 1 + i, _upToDate[i]);
                    }
                }
                else
                {
                    foreach (var row in _upToDate)
                    {
                        Items.Remove(row);
                    }
                }
            }));
            if (_upToDateExpanded)
            {
                AddRange(_upToDate);
            }
        }

        AddSourcesFooter();
    }

    private void AddSourcesFooter()
    {
        if (_lastScan is null || _lastScan.Sources.Count == 0)
        {
            return;
        }

        // Say what each source answered. "27 drivers offered" read as 27 updates on an up-to-date PC.
        var lines = _lastScan.Sources.Select(s => s.Succeeded
            ? new SourceLine(s.OfferCount == 0
                ? $"{s.SourceName} has no drivers for this PC's devices."
                : $"{s.SourceName}: compared {Plural(s.OfferCount, "driver", "drivers")} with the ones you have.", false)
            : new SourceLine($"{s.SourceName} could not be checked. {s.Error}", true)).ToList();
        Items.Add(new SourcesFooterViewModel(lines));
    }

    private void AddRange(IEnumerable<object> items)
    {
        foreach (var item in items)
        {
            Items.Add(item);
        }
    }

    // ----- Install -----
    public async Task InstallAsync()
    {
        if (_services is null || Phase != AppPhase.Results)
        {
            return;
        }

        var rows = SelectedRows().ToList();
        if (rows.Count == 0)
        {
            return;
        }

        if (Find?.IsSaving == true)
        {
            ShowError("Drivers are still downloading in Find drivers", "Install when they finish, or stop them in Find drivers.");
            return;
        }

        if (!_services.Elevation.CanInstall)
        {
            if (CanRelaunchElevated && _services.Elevation.TryRelaunchElevated(["--autoscan"]))
            {
                RequestClose?.Invoke();
                return;
            }

            ShowElevationBanner = true;
            ShowError("Drivers were not installed", OperatingSystem.IsWindows()
                ? "Installing drivers needs administrator rights. Choose Restart as administrator, then install again."
                : "Installing drivers needs pkexec. Install polkit, then install again.");
            return;
        }

        DismissError();
        using var cts = new CancellationTokenSource();
        _cts = cts;
        _installRows = rows;
        _installMap = new Dictionary<DriverOffer, DriverRowViewModel>(ReferenceEqualityComparer.Instance);
        foreach (var row in rows)
        {
            row.BeginInstall();
            _installMap[row.Offer!] = row;
        }

        _lastInstallStatus = null;
        _stopRequested = false;
        Phase = AppPhase.Installing;
        IsProgressVisible = true;
        OverallProgress = 0;
        PrimaryText = "Stop after this driver";
        PrimaryIsAccent = false;
        IsPrimaryEnabled = true;
        SecondaryText = null;
        StepText = null;
        Items.Clear();
        Items.Add(new GroupHeaderViewModel("Installing", rows.Count, false, true));
        AddRange(rows);
        UpdateInstallHero();

        var restorePointPending = _settings.CreateRestorePoint && _services.RestorePoints.IsSupported;
        var progress = new Progress<InstallProgress>(OnInstallProgress);
        var status = new Progress<string>(s =>
        {
            _lastInstallStatus = s;
            UpdateInstallHero();
        });
        var coordinator = _services.CreateInstallCoordinator();
        var stopped = false;
        try
        {
            // One package per call, so "Stop after this driver" never interrupts an installer.
            // A package that covers several devices (e.g. a chipset utility) is passed as one
            // batch, so it downloads and installs once and every covered row gets the result.
            // The token is checked only between packages; the running one always finishes.
            // Chipset first, graphics next, network drivers last (see InstallOrder).
            var packages = InstallOrder.Sort(rows.Select(r => r.Offer!))
                .GroupBy(InstallCoordinator.PackageKey, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.ToList())
                .ToList();
            foreach (var package in packages)
            {
                if (cts.IsCancellationRequested)
                {
                    stopped = true;
                    _log.Info("Install stopped by the user after the current driver");
                    break;
                }

                var withRestorePoint = restorePointPending && package[0].Install.Method != InstallMethod.OpenUrl;
                restorePointPending &= !withRestorePoint;
                await Task.Run(() => coordinator.InstallAsync(package, withRestorePoint, progress, status, CancellationToken.None));
            }
        }
        catch (Exception ex)
        {
            _log.Error("Install failed", ex);
            ShowError("Installing stopped", $"{ex.Message} Drivers that finished are listed below.");
        }
        finally
        {
            _cts = null;
        }

        // Progress<T> posts to the UI thread; let queued reports land before summarising.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        ShowDone(stopped);
    }

    private void OnInstallProgress(InstallProgress p)
    {
        if (_installMap.TryGetValue(p.Offer, out var row) && row.Apply(p, _stopRequested))
        {
            UpdateInstallHero();
            InstallProgressed?.Invoke();
        }
    }

    /// <summary>Number of rows that have reached <paramref name="stage"/> or later (for screenshot mode).</summary>
    public int RowsAtOrPast(InstallStage stage) => _installRows.Count(r => r.Stage >= stage);

    private void UpdateInstallHero()
    {
        if (Phase != AppPhase.Installing)
        {
            return;
        }

        var total = _installRows.Count;
        var done = _installRows.Count(r => r.IsTerminal);
        var current = _installRows.FirstOrDefault(r => r.IsActive);
        Headline = $"Installing {Math.Min(done + 1, total)} of {total}";
        Support = current is null
            ? _lastInstallStatus ?? "Getting ready"
            : $"{StageVerb(current.Stage)} {current.Offer!.Title} from {current.Offer.SourceName}";
        OverallProgress = total == 0 ? 0 : (done + (current is { Stage: InstallStage.Downloading } ? current.StageFraction * 0.5 : current is null ? 0 : 0.5)) / total * 100;
        StripContacts = [.. _installRows.Select(r => r.IsTerminal ? (r.Succeeded ? StatusTone.UpToDate : StatusTone.Missing) : r.IsActive ? StatusTone.Update : StatusTone.Neutral)];
        StripSummary = $"{done} of {total} finished";
        Legend.Clear();
        Legend.Add(new LegendItem(StatusTone.UpToDate, $"{done} finished"));
        Legend.Add(new LegendItem(StatusTone.Update, current is null ? "0 in progress" : "1 in progress"));
        Legend.Add(new LegendItem(StatusTone.Neutral, $"{total - done - (current is null ? 0 : 1)} waiting"));
    }

    private static string StageVerb(InstallStage stage) => stage switch
    {
        InstallStage.Downloading => "Downloading",
        InstallStage.Verifying => "Verifying",
        _ => "Installing",
    };

    private void ShowDone(bool stopped)
    {
        foreach (var row in _installRows)
        {
            row.MarkNotStarted();
        }

        var total = _installRows.Count;
        var succeeded = _installRows.Where(r => r.Succeeded).ToList();
        var failed = _installRows.Where(r => !r.Succeeded).ToList();
        var restart = succeeded.Count(r => r.NeedsRestart);

        Phase = AppPhase.Done;
        IsProgressVisible = false;
        StepText = null;
        Headline = failed.Count == 0
            ? Plural(succeeded.Count, "driver installed", "drivers installed")
            : succeeded.Count == 0 ? "No drivers were installed" : $"{succeeded.Count} of {total} drivers installed";

        var sentences = new List<string>();
        if (restart > 0)
        {
            sentences.Add($"Restart your PC to finish installing {Plural(restart, "driver", "drivers")}.");
        }

        if (stopped)
        {
            sentences.Add("You stopped installing, so the rest were left as they were.");
        }
        else if (failed.Count > 0)
        {
            sentences.Add(failed.Count == 1 ? "1 driver was not installed. The reason is below." : $"{failed.Count} drivers were not installed. The reasons are below.");
        }

        if (sentences.Count == 0)
        {
            sentences.Add("Everything you selected is installed. Scan again to confirm.");
        }

        Support = string.Join(" ", sentences);

        if (restart > 0)
        {
            PrimaryText = "Restart now";
            SecondaryText = "Scan again";
        }
        else
        {
            PrimaryText = "Scan again";
            SecondaryText = null;
        }

        PrimaryIsAccent = true;
        IsPrimaryEnabled = true;

        StripContacts = [.. _installRows.Select(r => r.Succeeded ? StatusTone.UpToDate : r.Stage == InstallStage.Skipped ? StatusTone.Neutral : StatusTone.Missing)];
        Legend.Clear();
        Legend.Add(new LegendItem(StatusTone.Installed, $"{succeeded.Count} installed"));
        if (restart > 0)
        {
            Legend.Add(new LegendItem(StatusTone.Restart, Plural(restart, "needs a restart", "need a restart")));
        }

        // Skipped means two things: never started (the user stopped first), or run but changed nothing.
        var notStarted = failed.Count(r => r.IsNotStarted);
        var unchanged = failed.Count(r => r.Stage == InstallStage.Skipped && !r.IsNotStarted);
        var notInstalled = failed.Count - notStarted - unchanged;
        if (notInstalled > 0)
        {
            Legend.Add(new LegendItem(StatusTone.Failed, $"{notInstalled} not installed"));
        }

        if (unchanged > 0)
        {
            Legend.Add(new LegendItem(StatusTone.NoDriver, $"{unchanged} left unchanged"));
        }

        if (notStarted > 0)
        {
            Legend.Add(new LegendItem(StatusTone.NoDriver, $"{notStarted} not started"));
        }

        StripSummary = string.Join(", ", Legend.Select(l => l.Text));

        Items.Clear();
        if (failed.Count > 0)
        {
            Items.Add(new GroupHeaderViewModel("Not installed", failed.Count, false, true));
            AddRange(failed);
        }

        if (succeeded.Count > 0)
        {
            Items.Add(new GroupHeaderViewModel("Installed", succeeded.Count, false, true));
            AddRange(succeeded);
        }
    }

    // ----- Helpers -----
    private void ShowError(string title, string message)
    {
        ErrorTitle = title;
        ErrorMessage = message;
    }

    private void SetTheme(ThemePreference theme)
    {
        if (theme == _settings.Theme)
        {
            return;
        }

        Save(_settings with { Theme = theme });
        OnPropertyChanged(nameof(ThemeIsSystem));
        OnPropertyChanged(nameof(ThemeIsLight));
        OnPropertyChanged(nameof(ThemeIsDark));
        ThemeChanged?.Invoke(theme);
    }

    private void Save(AppSettings settings)
    {
        _settings = settings;
        _settingsStore.Save(settings);
    }

    private static string Plural(int n, string one, string many) =>
        n == 1 ? $"1 {one}" : $"{n.ToString(Culture)} {many}";

    /// <summary>Screenshot mode: swaps in a non-elevated banner without touching Core.</summary>
    internal void SimulateNotElevated()
    {
        _elevationNeeded = true;
        ShowElevationBanner = true;
        CanRelaunchElevated = true;
        ElevationText = "You can scan now. Installing needs this app to run as administrator.";
    }
}
