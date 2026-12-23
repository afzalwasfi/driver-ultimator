using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Tests.Engine;

public class ScanEngineMergeTests
{
    private static readonly SystemInfo Sys = new() { Os = OsFamily.Windows, OsName = "Windows", OsVersion = "10.0.19045", Architecture = "x64" };

    private static DriverOffer Offer(string source, string version, string? device, bool? newer = null) => new()
    {
        SourceId = source,
        SourceName = source,
        Title = $"{source} driver",
        Version = version,
        DeviceInstanceId = device,
        NewerThanInstalled = newer,
        Install = new InstallSpec { Method = InstallMethod.SilentExe },
    };

    [Fact]
    public void Newest_offer_across_sources_wins()
    {
        var gpu = new DeviceInfo { InstanceId = "gpu", Name = "GPU", DriverVersion = "31.0.101.2000" };
        var result = ScanEngine.Merge(Sys, [gpu], [Offer("hp", "31.0.101.2130", "gpu"), Offer("mucatalog", "31.0.101.2145", "gpu")], []);

        var report = Assert.Single(result.Devices);
        Assert.Equal(DriverStatus.UpdateAvailable, report.Status);
        Assert.Equal("mucatalog", report.BestOffer!.SourceId);
        Assert.Equal("hp", Assert.Single(report.OtherOffers).SourceId);
    }

    [Fact]
    public void Offers_that_are_not_newer_are_dropped()
    {
        var wifi = new DeviceInfo { InstanceId = "wifi", Name = "Wi-Fi", DriverVersion = "23.110.0.5" };
        var result = ScanEngine.Merge(Sys, [wifi], [Offer("hp", "23.110.0.5", "wifi"), Offer("dell", "22.0", "wifi")], []);

        Assert.Equal(DriverStatus.UpToDate, Assert.Single(result.Devices).Status);
        Assert.Equal(0, result.UpdateCount);
    }

    [Fact]
    public void Generic_driver_counts_as_missing_and_any_offer_fixes_it()
    {
        var gpu = new DeviceInfo { InstanceId = "gpu", Name = "Basic display", DriverVersion = "10.0.19041.868", UsesGenericDriver = true };
        var result = ScanEngine.Merge(Sys, [gpu], [Offer("hp", "1.0", "gpu")], []);

        Assert.Equal(DriverStatus.MissingWithFix, Assert.Single(result.Devices).Status);
        Assert.Equal(1, result.MissingCount);
    }

    [Fact]
    public void Missing_device_without_offers_is_reported()
    {
        var unknown = new DeviceInfo { InstanceId = "x", Name = "Unknown device", State = DeviceState.MissingDriver, ProblemCode = 28 };
        var result = ScanEngine.Merge(Sys, [unknown], [], []);

        Assert.Equal(DriverStatus.MissingNoFix, Assert.Single(result.Devices).Status);
    }

    [Fact]
    public void Source_decision_overrides_version_compare()
    {
        var nv = new DeviceInfo { InstanceId = "nv", Name = "RTX", DriverVersion = "32.0.15.6094" };
        var result = ScanEngine.Merge(Sys, [nv], [Offer("nvidia", "621.47", "nv", newer: true)], []);

        Assert.Equal(DriverStatus.UpdateAvailable, Assert.Single(result.Devices).Status);
    }

    [Fact]
    public void Offers_without_a_known_device_become_standalone()
    {
        var result = ScanEngine.Merge(Sys, [], [Offer("fwupd", "1.2.3", null), Offer("hp", "1.0", "gone")], []);

        Assert.Equal(2, result.StandaloneOffers.Count);
        Assert.Equal(2, result.UpdateCount);
    }

    [Theory]
    // HP Wireless Button: HP's catalog has 2.1.17.45138 from 2022, the PC runs 2.1.17.7 from 2025.
    [InlineData("2.1.17.7", "2025-10-23", "HP Inc.", "2.1.17.45138", "2022-06-14", false)]
    // HP Hotkey filter: catalog 11.1.9.1 from April 2025, the PC runs 8.10.52.464 from March 2026.
    [InlineData("8.10.52.464", "2026-03-10", "HP Development Company, L.P.", "11.1.9.1", "2025-04-03", false)]
    // A newer driver with a newer date is still an update.
    [InlineData("8.10.52.464", "2026-03-10", "HP Development Company, L.P.", "11.1.9.1", "2026-09-01", true)]
    // Same date (or a day apart from time zone rounding): the version decides.
    [InlineData("1.0.0.1", "2025-05-01", "Intel", "1.0.0.2", "2025-04-30", true)]
    // Microsoft's inbox drivers rank below an exact hardware ID match, so the date does not matter.
    [InlineData("10.0.19041.2486", "2026-01-01", "Microsoft", "11.0.0.1", "2022-06-14", true)]
    public void Offer_dated_older_than_the_vendor_driver_in_use_is_not_an_update(
        string installedVersion, string installedDate, string provider, string offeredVersion, string offeredDate, bool expected)
    {
        var device = new DeviceInfo
        {
            InstanceId = "dev",
            Name = "Device",
            DriverVersion = installedVersion,
            DriverDate = DateOnly.Parse(installedDate, System.Globalization.CultureInfo.InvariantCulture),
            DriverProvider = provider,
        };
        var offer = Offer("hp", offeredVersion, "dev") with { DriverDate = DateOnly.Parse(offeredDate, System.Globalization.CultureInfo.InvariantCulture) };

        var result = ScanEngine.Merge(Sys, [device], [offer], []);

        Assert.Equal(expected ? DriverStatus.UpdateAvailable : DriverStatus.UpToDate, Assert.Single(result.Devices).Status);
    }

    [Fact]
    public void Offer_without_a_driver_date_falls_back_to_the_version()
    {
        var device = new DeviceInfo { InstanceId = "dev", Name = "Device", DriverVersion = "1.0", DriverDate = new DateOnly(2026, 1, 1), DriverProvider = "HP Inc." };

        var result = ScanEngine.Merge(Sys, [device], [Offer("hp", "2.0", "dev")], []);

        Assert.Equal(DriverStatus.UpdateAvailable, Assert.Single(result.Devices).Status);
    }

    [Fact]
    public void Missing_devices_sort_first()
    {
        var ok = new DeviceInfo { InstanceId = "a", Name = "A", DriverVersion = "1.0" };
        var missing = new DeviceInfo { InstanceId = "b", Name = "B", State = DeviceState.MissingDriver };
        var result = ScanEngine.Merge(Sys, [ok, missing], [], []);

        Assert.Equal("b", result.Devices[0].Device.InstanceId);
    }
}
