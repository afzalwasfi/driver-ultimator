using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverUltimator.App.Controls;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;

namespace DriverUltimator.App.ViewModels;

/// <summary>A plain line in the search panel: no matches, a source that failed, or a reminder.</summary>
public sealed record FindNote(string Text, bool IsWarning = false);

/// <summary>A PC model a catalog found. Choosing it lists the model's drivers.</summary>
public sealed partial class ModelResultViewModel(ModelMatch match, bool isThisPc, Action<ModelResultViewModel> open)
{
    public ModelMatch Match { get; } = match;

    public string Name => Match.Name;

    public bool IsThisPc { get; } = isThisPc;

    /// <summary>Which catalog and under what key, e.g. "HP, system board 83B2".</summary>
    public string Detail => $"{Match.Vendor}, {KeyLabel(Match.CatalogId)} {Match.Key}";

    public string AliasText => Match.Aliases.Count == 0 ? string.Empty : "Also listed as " + string.Join(", ", Match.Aliases);

    public bool HasAliases => Match.Aliases.Count > 0;

    public string AccessibleName => IsThisPc ? $"Show drivers for {Name}, this PC" : $"Show drivers for {Name}";

    [RelayCommand]
    private void Open() => open(this);

    internal static string KeyLabel(string catalogId) => catalogId.ToLowerInvariant() switch
    {
        "hp" => "system board",
        "dell" => "system ID",
        "lenovo" => "machine type",
        _ => "model",
    };
}

/// <summary>One driver package that can be downloaded, with its save progress and result.</summary>
public sealed partial class FoundDriverViewModel : ObservableObject
{
    private static readonly CultureInfo Culture = CultureInfo.CurrentCulture;
    private readonly Action _selectionChanged;
    private bool _finished;

    public FoundDriverViewModel(DriverOffer offer, bool selected, Action selectionChanged)
    {
        Offer = offer;
        _isSelected = selected;
        _selectionChanged = selectionChanged;
    }

    public DriverOffer Offer { get; }

    public string Title => Offer.Title;

    public string Version => Offer.Version;

    public string Category => Offer.Category;

    public string ReleaseText => Offer.ReleaseDate is { } d ? "Released " + d.ToString("d MMM yyyy", Culture) : string.Empty;

    public string SizeText => FormatSize(Offer.Download?.SizeBytes);

    public string Description => Offer.Description ?? string.Empty;

    public bool HasDescription => !string.IsNullOrWhiteSpace(Offer.Description);

    public string SelectName => $"Download {Title}";

    public bool HasDetailsUrl => Offer.DetailsUrl is not null;

    public Func<Uri, Task>? OpenUrl { get; init; }

    private bool _isSelected;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _selectionChanged();
            }
        }
    }

    [ObservableProperty]
    public partial bool CanSelect { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? StatusText { get; set; }

    public bool HasStatus => StatusText is not null;

    [ObservableProperty]
    public partial StatusTone Tone { get; set; } = StatusTone.Neutral;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResultDetail))]
    public partial string? ResultDetail { get; set; }

    public bool HasResultDetail => !string.IsNullOrEmpty(ResultDetail);

    [ObservableProperty]
    public partial bool ShowProgress { get; set; }

    [ObservableProperty]
    public partial bool ProgressIndeterminate { get; set; }

    [ObservableProperty]
    public partial double Fraction { get; set; }

    internal void MarkWaiting()
    {
        _finished = false;
        Tone = StatusTone.Neutral;
        StatusText = "Waiting";
        ResultDetail = null;
        ShowProgress = false;
    }

    internal void MarkProgress(double? fraction)
    {
        // Byte counts arrive from another thread and can land after the result; the result wins.
        if (_finished)
        {
            return;
        }

        Tone = StatusTone.Neutral;
        StatusText = "Downloading";
        ShowProgress = true;
        ProgressIndeterminate = fraction is null;
        Fraction = fraction ?? 0;
    }

    internal void MarkResult(SavedDriver saved)
    {
        _finished = true;
        ShowProgress = false;
        if (saved.Succeeded)
        {
            Tone = StatusTone.Installed;
            StatusText = "Saved";
            ResultDetail = saved.Signer is { } signer
                ? $"{Path.GetFileName(saved.FilePath)}, signed by {signer}"
                : Path.GetFileName(saved.FilePath);
        }
        else
        {
            Tone = StatusTone.Failed;
            StatusText = "Not saved";
            ResultDetail = saved.Error;
        }
    }

    internal void ClearStatus()
    {
        if (_finished)
        {
            return;
        }

        StatusText = null;
        ResultDetail = null;
        ShowProgress = false;
    }

    [RelayCommand]
    private async Task OpenDetails()
    {
        if (Offer.DetailsUrl is { } url && OpenUrl is not null)
        {
            await OpenUrl(url);
        }
    }

    internal static string FormatSize(long? bytes) => bytes switch
    {
        null or <= 0 => string.Empty,
        < 1024 * 1024 => $"{Math.Max(1, bytes.Value / 1024).ToString(Culture)} KB",
        < 1024L * 1024 * 1024 => $"{(bytes.Value / (1024d * 1024)).ToString("0.#", Culture)} MB",
        _ => $"{(bytes.Value / (1024d * 1024 * 1024)).ToString("0.##", Culture)} GB",
    };
}
