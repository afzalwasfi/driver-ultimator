namespace DriverUltimator.Core.Models;

public enum DriverStatus
{
    UpToDate,
    UpdateAvailable,

    /// <summary>The device has no working driver and a source has one.</summary>
    MissingWithFix,

    /// <summary>The device has no working driver and no source had one.</summary>
    MissingNoFix,
}

/// <summary>One device and the best driver any source offered for it.</summary>
public sealed record DeviceReport
{
    public required DeviceInfo Device { get; init; }

    public required DriverStatus Status { get; init; }

    /// <summary>The newest offer across all sources, or null.</summary>
    public DriverOffer? BestOffer { get; init; }

    /// <summary>All other offers for this device, newest first.</summary>
    public IReadOnlyList<DriverOffer> OtherOffers { get; init; } = [];
}

/// <summary>How one source did during a scan.</summary>
public sealed record SourceReport(string SourceId, string SourceName, bool Succeeded, int OfferCount, string? Error, TimeSpan Duration);

public sealed record ScanResult
{
    public required SystemInfo System { get; init; }

    public required IReadOnlyList<DeviceReport> Devices { get; init; }

    /// <summary>Updates not tied to a single device: firmware, BIOS, Linux driver packages.</summary>
    public IReadOnlyList<DriverOffer> StandaloneOffers { get; init; } = [];

    public required IReadOnlyList<SourceReport> Sources { get; init; }

    public required DateTimeOffset CompletedAt { get; init; }

    public int UpdateCount => Devices.Count(d => d.Status == DriverStatus.UpdateAvailable) + StandaloneOffers.Count;

    public int MissingCount => Devices.Count(d => d.Status is DriverStatus.MissingWithFix or DriverStatus.MissingNoFix);
}
