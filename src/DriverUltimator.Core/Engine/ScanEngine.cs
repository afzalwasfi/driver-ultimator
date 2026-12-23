using System.Diagnostics;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;
using DriverUltimator.Core.Versioning;

namespace DriverUltimator.Core.Engine;

/// <summary>
/// Runs every applicable source in parallel and keeps the newest offer per device.
/// A failing source is recorded in <see cref="ScanResult.Sources"/> and never stops the scan.
/// </summary>
public sealed class ScanEngine(
    ISystemInfoProvider systemInfo,
    IDeviceInventory inventory,
    IReadOnlyList<IDriverSource> sources,
    IAppLog log)
{
    private const string NvidiaVendorId = "10DE";

    public async Task<ScanResult> ScanAsync(IProgress<string>? status, CancellationToken ct)
    {
        status?.Report("Reading system details");
        var system = await systemInfo.GetAsync(ct).ConfigureAwait(false);
        log.Info($"System: {system.Manufacturer} {system.Model} | {system.OsName} {system.OsVersion} {system.Architecture}");

        status?.Report("Listing devices");
        var devices = await inventory.GetDevicesAsync(ct).ConfigureAwait(false);
        log.Info($"Found {devices.Count} devices, {devices.Count(d => d.State != DeviceState.Ok || d.UsesGenericDriver)} without a proper driver");

        var applicable = sources.Where(s => SafeIsSupported(s, system)).ToList();
        log.Info($"Sources: {string.Join(", ", applicable.Select(s => s.Id))}");

        var runs = applicable.Select(s => RunSourceAsync(s, system, devices, status, ct)).ToList();
        var outcomes = await Task.WhenAll(runs).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var allOffers = outcomes.SelectMany(o => o.Offers).ToList();
        return Merge(system, devices, allOffers, [.. outcomes.Select(o => o.Report)]);
    }

    /// <summary>Pure merge step, public so it can be tested without any I/O.</summary>
    public static ScanResult Merge(SystemInfo system, IReadOnlyList<DeviceInfo> devices, IReadOnlyList<DriverOffer> offers, IReadOnlyList<SourceReport> sourceReports)
    {
        var byDevice = offers
            .Where(o => o.DeviceInstanceId is not null)
            .GroupBy(o => o.DeviceInstanceId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var reports = new List<DeviceReport>(devices.Count);
        foreach (var device in devices)
        {
            byDevice.TryGetValue(device.InstanceId, out var candidates);
            var needsDriver = device.State != DeviceState.Ok || device.UsesGenericDriver || device.DriverVersion is null;

            var useful = (candidates ?? [])
                .Where(o => needsDriver || IsNewer(o, device))
                .OrderByDescending(o => VersionFor(device, o.EffectiveVersion), Comparer<DriverVersion?>.Create(CompareNullable))
                .ThenByDescending(o => o.ReleaseDate)
                .ThenBy(o => o.Install.Method == InstallMethod.OpenUrl ? 1 : 0)
                .ToList();

            var best = useful.FirstOrDefault();
            var status = (needsDriver, best) switch
            {
                (true, not null) => DriverStatus.MissingWithFix,
                (true, null) => DriverStatus.MissingNoFix,
                (false, not null) => DriverStatus.UpdateAvailable,
                _ => DriverStatus.UpToDate,
            };

            reports.Add(new DeviceReport
            {
                Device = device,
                Status = status,
                BestOffer = best,
                OtherOffers = useful.Skip(1).ToList(),
            });
        }

        var known = new HashSet<string>(devices.Select(d => d.InstanceId), StringComparer.OrdinalIgnoreCase);
        var standalone = offers
            .Where(o => o.DeviceInstanceId is null || !known.Contains(o.DeviceInstanceId))
            .ToList();

        return new ScanResult
        {
            System = system,
            Devices = reports
                .OrderBy(r => r.Status switch
                {
                    DriverStatus.MissingWithFix => 0,
                    DriverStatus.MissingNoFix => 1,
                    DriverStatus.UpdateAvailable => 2,
                    _ => 3,
                })
                .ThenBy(r => r.Device.DeviceClass, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Device.Name, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            StandaloneOffers = standalone,
            Sources = sourceReports,
            CompletedAt = DateTimeOffset.Now,
        };
    }

    internal static bool IsNewer(DriverOffer offer, DeviceInfo device)
    {
        if (offer.NewerThanInstalled is { } decided)
        {
            return decided;
        }

        var offered = VersionFor(device, offer.EffectiveVersion);
        var installed = VersionFor(device, device.DriverVersion);
        if (offered is null)
        {
            return false;
        }

        if (installed is null)
        {
            return true;
        }

        // A version written as a date ("2024-08-13") says nothing against a dotted one: read as 2024.8.13
        // it would beat 31.0.101.2130 on every scan. Compare it with the installed driver's date instead.
        if (offered.IsDate != installed.IsDate)
        {
            return offered.IsDate && device.DriverDate is { } installedDate &&
                new DateOnly((int)offered.Parts[0], (int)offered.Parts[1], (int)offered.Parts[2]) > installedDate;
        }

        if (IsOlderThanInstalledByDate(offer, device))
        {
            return false;
        }

        if (IsNewerThanInstalledByDate(offer, device))
        {
            return true;
        }

        return offered > installed;
    }

    /// <summary>
    /// Windows ranks drivers that match a device equally by date first and version second, so a
    /// package whose driver is older than the vendor driver in use gets staged but never used, and
    /// would be offered again after every install. HP numbers some drivers inconsistently
    /// (2.1.17.45138 from 2022 vs 2.1.17.7 from 2025), which makes the version alone misleading.
    /// Microsoft's inbox drivers are left out: a vendor driver that matches the exact hardware ID
    /// outranks them whatever its date. One day of slack absorbs time zone rounding.
    /// </summary>
    internal static bool IsOlderThanInstalledByDate(DriverOffer offer, DeviceInfo device) =>
        DaysNewerThanInstalled(offer, device) is < -1;

    /// <summary>
    /// The other half of the same rule: a driver dated after the vendor driver in use is the one Windows
    /// picks, even when its number is lower. Intel restarted the Thunderbolt driver's numbering with the
    /// DCH driver (1.41.1379.0 from 2023 replaces 17.4.78.21 from 2018 on the same hardware ID). Once it is
    /// installed the dates are equal, so it is not offered again. Microsoft's inbox drivers are left out,
    /// for the reason above: whether a vendor driver replaces one depends on the IDs matched, not the date.
    /// </summary>
    internal static bool IsNewerThanInstalledByDate(DriverOffer offer, DeviceInfo device) =>
        DaysNewerThanInstalled(offer, device) is > 1;

    /// <summary>Days between the offered and the installed driver date, or null when either is unknown or the installed driver is Microsoft's.</summary>
    private static int? DaysNewerThanInstalled(DriverOffer offer, DeviceInfo device)
    {
        if (offer.DriverDate is not { } offeredDate || device.DriverDate is not { } installedDate)
        {
            return null;
        }

        if (device.DriverProvider is null || device.DriverProvider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return offeredDate.DayNumber - installedDate.DayNumber;
    }

    /// <summary>
    /// A version on the scale used to compare drivers for <paramref name="device"/>. NVIDIA GPUs have two
    /// numberings for one driver: Windows shows 32.0.15.8157 where NVIDIA says 581.57, and read as plain
    /// numbers 581.57 is always "newer". For an NVIDIA display adapter every Windows-style version is
    /// converted to NVIDIA's, so offers from the NVIDIA site, an OEM catalog and the Microsoft Update
    /// Catalog rank against each other and the installed driver correctly.
    /// </summary>
    internal static DriverVersion? VersionFor(DeviceInfo device, string? version)
    {
        if (IsNvidiaDisplay(device) && NvidiaVersion.FromWindowsVersion(version) is { } nvidia)
        {
            return DriverVersion.ParseOrNull(nvidia);
        }

        return DriverVersion.ParseOrNull(version);
    }

    private static bool IsNvidiaDisplay(DeviceInfo device) =>
        string.Equals(device.VendorId, NvidiaVendorId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(device.DeviceClass, "Display", StringComparison.OrdinalIgnoreCase);

    private static int CompareNullable(DriverVersion? a, DriverVersion? b) => (a, b) switch
    {
        (null, null) => 0,
        (null, _) => -1,
        (_, null) => 1,
        _ => a.CompareTo(b),
    };

    private bool SafeIsSupported(IDriverSource source, SystemInfo system)
    {
        try
        {
            return source.IsSupported(system);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Error($"Source {source.Id} failed its support check", ex);
            return false;
        }
    }

    private async Task<(IReadOnlyList<DriverOffer> Offers, SourceReport Report)> RunSourceAsync(
        IDriverSource source, SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            status?.Report($"Checking {source.DisplayName}");
            var offers = await source.FindOffersAsync(system, devices, status, ct).ConfigureAwait(false);
            log.Info($"{source.Id}: {offers.Count} offers in {sw.Elapsed.TotalSeconds:0.0}s");
            return (offers, new SourceReport(source.Id, source.DisplayName, true, offers.Count, null, sw.Elapsed));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Error($"{source.Id} failed", ex);
            return ([], new SourceReport(source.Id, source.DisplayName, false, 0, ex.Message, sw.Elapsed));
        }
    }
}
