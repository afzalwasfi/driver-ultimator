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

    [Fact]
    public void Missing_devices_sort_first()
    {
        var ok = new DeviceInfo { InstanceId = "a", Name = "A", DriverVersion = "1.0" };
        var missing = new DeviceInfo { InstanceId = "b", Name = "B", State = DeviceState.MissingDriver };
        var result = ScanEngine.Merge(Sys, [ok, missing], [], []);

        Assert.Equal("b", result.Devices[0].Device.InstanceId);
    }
}
