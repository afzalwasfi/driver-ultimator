using System.Text.Json.Serialization;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;

namespace DriverUltimator.Cli;

// The --json output. These records are the documented contract (see README.md next to this file):
// they are mapped from the Core models by hand so a change in Core never changes the schema
// silently. Every property is always written, null when unknown. Adding a property is allowed
// within a schema version; renaming, removing or retyping one needs SchemaVersion + 1.

internal static class JsonSchema
{
    public const int Version = 1;
}

internal sealed record ScanJson(
    int SchemaVersion,
    string ToolVersion,
    DateTimeOffset CompletedAt,
    SystemJson System,
    ScanSummaryJson Summary,
    IReadOnlyList<DeviceJson> Missing,
    IReadOnlyList<DeviceJson> Updates,
    IReadOnlyList<OfferJson> Firmware,
    IReadOnlyList<DeviceJson> UpToDate,
    IReadOnlyList<SourceJson> Sources);

internal sealed record SystemJson(
    string Os,
    string OsName,
    string OsVersion,
    string Architecture,
    string? Manufacturer,
    string? Model);

internal sealed record ScanSummaryJson(
    int Missing,
    int MissingWithFix,
    int Updates,
    int Firmware,
    int UpToDate,
    int SourcesFailed,
    bool UpdatesAvailable);

internal sealed record DeviceJson(
    string Device,
    string InstanceId,
    string? DeviceClass,
    string Status,
    string? InstalledVersion,
    DateOnly? InstalledDate,
    string? InstalledProvider,
    OfferJson? Offer);

internal sealed record OfferJson(
    string Title,
    string Version,
    DateOnly? ReleaseDate,
    string Category,
    string Source,
    string SourceName,
    bool IsFirmware,
    bool MayRequireReboot,
    string? DownloadUrl,
    string? FileName,
    long? SizeBytes,
    string? DetailsUrl,
    string? Description);

internal sealed record SourceJson(
    string Id,
    string Name,
    bool Succeeded,
    int Count,
    string? Error,
    double Seconds);

internal sealed record FindJson(
    int SchemaVersion,
    string ToolVersion,
    string Query,
    IReadOnlyList<ModelJson> Models,
    IReadOnlyList<OfferJson> Drivers,
    IReadOnlyList<SourceJson> Sources);

internal sealed record ModelJson(
    string Catalog,
    string Vendor,
    string Name,
    string Key,
    IReadOnlyList<string> Aliases);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    WriteIndented = true)]
[JsonSerializable(typeof(ScanJson))]
[JsonSerializable(typeof(FindJson))]
internal sealed partial class CliJsonContext : JsonSerializerContext;

internal static class JsonMapper
{
    public static ScanJson Scan(ScanResult result, string toolVersion)
    {
        var groups = ScanGroups.From(result);
        return new ScanJson(
            JsonSchema.Version,
            toolVersion,
            result.CompletedAt,
            System(result.System),
            new ScanSummaryJson(
                groups.Missing.Count,
                groups.Missing.Count(d => d.Status == DriverStatus.MissingWithFix),
                groups.Updates.Count,
                groups.Firmware.Count,
                groups.UpToDate.Count,
                result.Sources.Count(s => !s.Succeeded),
                groups.HasSomethingToInstall),
            [.. groups.Missing.Select(Device)],
            [.. groups.Updates.Select(Device)],
            [.. groups.Firmware.Select(Offer)],
            [.. groups.UpToDate.Select(Device)],
            [.. result.Sources.Select(Source)]);
    }

    public static FindJson Find(FinderResult result, string toolVersion) => new(
        JsonSchema.Version,
        toolVersion,
        result.Query,
        [.. result.Models.Select(m => new ModelJson(m.CatalogId, m.Vendor, m.Name, m.Key, m.Aliases))],
        [.. result.Drivers.Select(Offer)],
        [.. result.Sources.Select(Source)]);

    public static string StatusName(DriverStatus status) => status switch
    {
        DriverStatus.MissingWithFix => "missing-with-fix",
        DriverStatus.MissingNoFix => "missing-no-fix",
        DriverStatus.UpdateAvailable => "update-available",
        _ => "up-to-date",
    };

    private static SystemJson System(SystemInfo s) => new(
        s.Os == OsFamily.Windows ? "windows" : "linux",
        s.OsName,
        s.OsVersion,
        s.Architecture,
        s.Manufacturer,
        s.Model);

    private static DeviceJson Device(DeviceReport r) => new(
        r.Device.Name,
        r.Device.InstanceId,
        r.Device.DeviceClass,
        StatusName(r.Status),
        r.Device.DriverVersion,
        r.Device.DriverDate,
        r.Device.DriverProvider,
        r.BestOffer is { } o ? Offer(o) : null);

    private static OfferJson Offer(DriverOffer o) => new(
        o.Title,
        o.Version,
        o.ReleaseDate,
        o.Category,
        o.SourceId,
        o.SourceName,
        o.IsFirmware,
        o.MayRequireReboot,
        o.Download?.Url.AbsoluteUri,
        o.Download?.FileName,
        o.Download?.SizeBytes,
        o.DetailsUrl?.AbsoluteUri,
        o.Description);

    private static SourceJson Source(SourceReport s) => new(
        s.SourceId,
        s.SourceName,
        s.Succeeded,
        s.OfferCount,
        s.Error,
        Math.Round(s.Duration.TotalSeconds, 1));
}

/// <summary>The four groups the app shows after a scan, in the same order and with the same rules.</summary>
internal sealed record ScanGroups(
    IReadOnlyList<DeviceReport> Missing,
    IReadOnlyList<DeviceReport> Updates,
    IReadOnlyList<DriverOffer> Firmware,
    IReadOnlyList<DeviceReport> UpToDate)
{
    /// <summary>
    /// What makes scan exit with 2: a missing driver a source has, a newer driver, or a standalone
    /// firmware or system update. A missing driver nobody offers is not something to install.
    /// </summary>
    public bool HasSomethingToInstall =>
        Missing.Any(d => d.Status == DriverStatus.MissingWithFix) || Updates.Count > 0 || Firmware.Count > 0;

    public static ScanGroups From(ScanResult result) => new(
        [.. result.Devices.Where(d => d.Status is DriverStatus.MissingWithFix or DriverStatus.MissingNoFix)
            .OrderBy(d => d.Status == DriverStatus.MissingNoFix ? 1 : 0)],
        [.. result.Devices.Where(d => d.Status == DriverStatus.UpdateAvailable)],
        result.StandaloneOffers,
        [.. result.Devices.Where(d => d.Status == DriverStatus.UpToDate)]);
}
