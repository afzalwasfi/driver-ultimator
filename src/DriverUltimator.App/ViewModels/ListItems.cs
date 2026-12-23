using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverUltimator.App.Controls;
using DriverUltimator.Core.Models;

namespace DriverUltimator.App.ViewModels;

/// <summary>A heading inside the results list. Collapsible headings fold their rows away.</summary>
public sealed partial class GroupHeaderViewModel(string title, int count, bool collapsible, bool expanded, Action<GroupHeaderViewModel>? toggled = null) : ObservableObject
{
    public string Title { get; } = title;

    public int Count { get; } = count;

    public string CountText { get; } = count.ToString(CultureInfo.CurrentCulture);

    public bool IsCollapsible { get; } = collapsible;

    public bool IsStatic => !IsCollapsible;

    public string AccessibleName => IsCollapsible
        ? $"{Title}, {Count} {(Count == 1 ? "device" : "devices")}, {(IsExpanded ? "shown" : "hidden")}"
        : $"{Title}, {Count}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial bool IsExpanded { get; set; } = expanded;

    partial void OnIsExpandedChanged(bool value) => toggled?.Invoke(this);

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;
}

/// <summary>
/// Firmware is never selected for you. Catalogs sometimes file firmware as a driver (Lenovo has listed
/// Management Engine firmware that way), so the title is checked as well as the flag.
/// </summary>
public static partial class FirmwareNames
{
    public static bool LooksLikeFirmware(DriverOffer offer) =>
        offer.IsFirmware || FirmwareWords().IsMatch(offer.Title) || FirmwareWords().IsMatch(offer.Category);

    [GeneratedRegex(@"\b(firmware|bios|uefi|thunderbolt\s+nvm|embedded\s+controller)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FirmwareWords();
}

/// <summary>One quiet line per driver source at the foot of the list.</summary>
public sealed record SourceLine(string Text, bool Failed);

public sealed class SourcesFooterViewModel(IReadOnlyList<SourceLine> lines, string title = "Sources checked")
{
    public IReadOnlyList<SourceLine> Lines { get; } = lines;

    public string Title { get; } = title;
}

/// <summary>One device (or standalone update) in the results, and later in the install list.</summary>
public sealed partial class DriverRowViewModel : ObservableObject
{
    private static readonly CultureInfo Culture = CultureInfo.CurrentCulture;
    private readonly Func<Uri, Task>? _openUrl;

    public DriverRowViewModel(DeviceReport report, Func<Uri, Task>? openUrl)
    {
        _openUrl = openUrl;
        Report = report;
        Offer = report.BestOffer;
        Name = report.Device.Name;
        Category = Offer?.Category ?? FriendlyClass(report.Device.DeviceClass);
        BaseTone = report.Status switch
        {
            DriverStatus.UpToDate => StatusTone.UpToDate,
            DriverStatus.UpdateAvailable => StatusTone.Update,
            DriverStatus.MissingWithFix => StatusTone.Missing,
            _ => StatusTone.NoDriver,
        };
        BaseStatusText = report.Status switch
        {
            DriverStatus.UpToDate => "Up to date",
            DriverStatus.UpdateAvailable => "Update available",
            DriverStatus.MissingWithFix => "Missing driver",
            _ => "No driver found",
        };

        var installed = report.Device.DriverVersion;
        if (Offer is not null)
        {
            PrimaryVersion = Offer.Version;
            SecondaryVersion = report.Device.UsesGenericDriver ? $"Generic driver {installed}"
                : installed is null ? "Not installed"
                : $"Installed {installed}";
        }
        else
        {
            PrimaryVersion = installed ?? "Not installed";
            SecondaryVersion = report.Status == DriverStatus.UpToDate ? "Installed version" : "No official source has one";
        }

        OtherSources = [.. report.OtherOffers.Select(o => $"{o.SourceName} also offers version {o.Version}{Released(o, ", released ")}.")];
        IsSelected = Offer is not null && !FirmwareNames.LooksLikeFirmware(Offer);
        InstallNote = installed is null || report.Device.UsesGenericDriver ? "New driver" : $"Replaces {installed}";
        Tone = BaseTone;
        StatusText = BaseStatusText;
    }

    /// <summary>A standalone update (firmware, BIOS, a Linux package) that isn't tied to one device.</summary>
    public DriverRowViewModel(DriverOffer offer, Func<Uri, Task>? openUrl)
    {
        _openUrl = openUrl;
        Offer = offer;
        Name = offer.Title;
        Category = offer.Category;
        BaseTone = StatusTone.Update;
        BaseStatusText = "Update available";
        PrimaryVersion = offer.Version;
        SecondaryVersion = offer.IsFirmware ? "Firmware update" : "System update";
        OtherSources = [];
        IsSelected = !FirmwareNames.LooksLikeFirmware(offer);
        InstallNote = SecondaryVersion;
        Tone = BaseTone;
        StatusText = BaseStatusText;
    }

    public DeviceReport? Report { get; }

    public DriverOffer? Offer { get; }

    public bool IsFirmware => Offer?.IsFirmware == true;

    public string Name { get; }

    public string Category { get; }

    public StatusTone BaseTone { get; }

    public string BaseStatusText { get; }

    public string PrimaryVersion { get; }

    public string SecondaryVersion { get; }

    /// <summary>What the install changes, once the row is in the install list.</summary>
    public string InstallNote { get; private set; } = string.Empty;

    public string VersionNote => InstallMode ? InstallNote : SecondaryVersion;

    public string SourceName => Offer?.SourceName ?? string.Empty;

    public string ReleaseText => Offer is null ? string.Empty : Released(Offer, "Released ").Trim();

    public bool HasOffer => Offer is not null;

    public bool HasSource => Offer is not null && !InstallMode;

    public IReadOnlyList<string> OtherSources { get; }

    public bool HasOtherSources => OtherSources.Count > 0;

    public string PackageText => Offer is null ? string.Empty : $"Package: {Offer.Title}, from {Offer.SourceName}.";

    public string? Description => string.IsNullOrWhiteSpace(Offer?.Description) ? null : Offer.Description;

    public bool HasDescription => Description is not null;

    public bool HasDetailsUrl => Offer?.DetailsUrl is not null;

    public string DetailsLinkText => Offer is null ? string.Empty : $"Open the {Offer.SourceName} page";

    public string SelectName => $"Install {Name}";

    public string ExpandName => IsExpanded ? $"Hide details for {Name}" : $"Show details for {Name}";

    public bool CanSelect => Offer is not null && !InstallMode;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandName))]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelect), nameof(HasSource), nameof(VersionNote))]
    public partial bool InstallMode { get; set; }

    [ObservableProperty]
    public partial StatusTone Tone { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(IsTerminal), nameof(ShowProgress))]
    public partial InstallStage Stage { get; set; } = InstallStage.Queued;

    [ObservableProperty]
    public partial double StageFraction { get; set; }

    [ObservableProperty]
    public partial bool StageIndeterminate { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResultDetail))]
    public partial string? ResultDetail { get; set; }

    public bool HasResultDetail => !string.IsNullOrEmpty(ResultDetail);

    public bool IsActive => Stage is InstallStage.Downloading or InstallStage.Verifying or InstallStage.Installing;

    public bool ShowProgress => InstallMode && IsActive;

    public bool IsTerminal => Stage is InstallStage.Succeeded or InstallStage.SucceededRebootRequired or InstallStage.Failed
        or InstallStage.Skipped or InstallStage.OpenedInBrowser;

    public bool Succeeded => Stage is InstallStage.Succeeded or InstallStage.SucceededRebootRequired or InstallStage.OpenedInBrowser;

    public bool NeedsRestart => Stage == InstallStage.SucceededRebootRequired;

    /// <summary>Installing stopped before this driver ran, as opposed to an installer that changed nothing.</summary>
    public bool IsNotStarted { get; private set; }

    public void BeginInstall()
    {
        IsNotStarted = false;
        InstallMode = true;
        IsExpanded = false;
        Stage = InstallStage.Queued;
        Tone = StatusTone.Neutral;
        StatusText = "Waiting";
        ResultDetail = null;
    }

    public void EndInstallMode()
    {
        InstallMode = false;
        Tone = BaseTone;
        StatusText = BaseStatusText;
        ResultDetail = null;
    }

    /// <summary>
    /// Applies a progress report. Stages only move forward: a late download report that arrives
    /// after "Installing" is ignored.
    /// </summary>
    public bool Apply(InstallProgress progress, bool stopRequested = false)
    {
        if (IsTerminal || Rank(progress.Stage) < Rank(Stage))
        {
            return false;
        }

        // Skipped after a stop, while still queued, means never reached. Otherwise the installer ran and
        // changed nothing (a shared package reports straight to its other queued rows, so both are needed).
        var notReached = stopRequested && Stage == InstallStage.Queued;
        Stage = progress.Stage;
        StageIndeterminate = progress.Fraction is null || progress.Stage != InstallStage.Downloading;
        StageFraction = progress.Fraction ?? 0;
        (Tone, StatusText) = progress.Stage switch
        {
            InstallStage.Downloading => (StatusTone.Working, progress.Fraction is { } f ? $"Downloading, {f:P0}" : "Downloading"),
            InstallStage.Verifying => (StatusTone.Working, "Verifying"),
            InstallStage.Installing => (StatusTone.Working, "Installing"),
            InstallStage.Succeeded => (StatusTone.Installed, "Installed"),
            InstallStage.SucceededRebootRequired => (StatusTone.Restart, "Installed, restart needed"),
            InstallStage.OpenedInBrowser => (StatusTone.Installed, "Opened the official download page"),
            InstallStage.Skipped => (StatusTone.NoDriver, "Nothing changed"),
            InstallStage.Failed => (StatusTone.Failed, "Not installed"),
            _ => (StatusTone.Neutral, "Waiting"),
        };
        if (progress.Stage == InstallStage.Failed)
        {
            ResultDetail = string.IsNullOrWhiteSpace(progress.Message) ? "The installer reported a problem. Details are in the log." : progress.Message;
        }
        else if (progress.Stage == InstallStage.Skipped && notReached)
        {
            // Never downloaded or run: installing stopped first.
            IsNotStarted = true;
            (Tone, StatusText) = (StatusTone.NoDriver, "Not started");
            ResultDetail = string.IsNullOrWhiteSpace(progress.Message) ? NotStartedDetail : progress.Message;
        }
        else if (progress.Stage == InstallStage.Skipped)
        {
            // The summary says "the reason is below", so keep the installer's reason.
            ResultDetail = string.IsNullOrWhiteSpace(progress.Message) ? "The installer ran but changed nothing. Details are in the log." : progress.Message;
        }

        return true;
    }

    public void MarkNotStarted()
    {
        if (!IsTerminal)
        {
            IsNotStarted = true;
            Stage = InstallStage.Skipped;
            Tone = StatusTone.NoDriver;
            StatusText = "Not started";
            ResultDetail = NotStartedDetail;
        }
    }

    private const string NotStartedDetail = "Not installed: installing stopped before this driver.";

    [RelayCommand]
    private void ToggleExpand() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private async Task OpenDetails()
    {
        if (Offer?.DetailsUrl is { } url && _openUrl is not null)
        {
            await _openUrl(url);
        }
    }

    private static int Rank(InstallStage stage) => stage switch
    {
        InstallStage.Queued => 0,
        InstallStage.Downloading => 1,
        InstallStage.Verifying => 2,
        InstallStage.Installing => 3,
        _ => 4,
    };

    private static string Released(DriverOffer offer, string prefix) =>
        offer.ReleaseDate is { } d ? prefix + d.ToString("d MMM yyyy", Culture) : string.Empty;

    private static string FriendlyClass(string? deviceClass) => deviceClass?.ToUpperInvariant() switch
    {
        null or "" => "Other device",
        "DISPLAY" => "Graphics",
        "NET" => "Network",
        "MEDIA" => "Audio",
        "BLUETOOTH" => "Bluetooth",
        "MOUSE" or "KEYBOARD" or "HIDCLASS" => "Input",
        "SYSTEM" => "System",
        "USB" => "USB",
        "CAMERA" or "IMAGE" => "Camera",
        "BIOMETRIC" => "Biometric",
        "PRINTER" => "Printer",
        "DISKDRIVE" or "SCSIADAPTER" or "HDC" => "Storage",
        "MONITOR" => "Monitor",
        "SENSOR" => "Sensor",
        _ => deviceClass,
    };
}
