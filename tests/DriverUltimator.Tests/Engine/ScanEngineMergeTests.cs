using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Windows;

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
    public void Offer_dated_newer_than_the_vendor_driver_in_use_is_an_update_whatever_its_number()
    {
        // HP EliteBook 840 G5: the Thunderbolt controller runs Intel's 17.4.78.21 from 2018, bound through
        // PCI\VEN_8086&DEV_15D9&CC_0880. HP's catalog lists the same ID for the 1.41.1379.0 driver from 2023.
        // Equally matching drivers are ranked by date first, so Windows would use the 2023 driver.
        var thunderbolt = new DeviceInfo
        {
            InstanceId = "tbt",
            Name = "Thunderbolt(TM) Controller - 15D9",
            DriverVersion = "17.4.78.21",
            DriverDate = new DateOnly(2018, 9, 6),
            DriverProvider = "Intel(R) Corporation",
        };
        var offer = Offer("hp", "1.41.1379.0", "tbt") with { DriverDate = new DateOnly(2023, 7, 27) };

        var result = ScanEngine.Merge(Sys, [thunderbolt], [offer], []);

        Assert.Equal(DriverStatus.UpdateAvailable, Assert.Single(result.Devices).Status);
    }

    [Fact]
    public void Once_the_newer_dated_driver_is_installed_it_is_not_offered_again()
    {
        var thunderbolt = new DeviceInfo
        {
            InstanceId = "tbt",
            Name = "Thunderbolt(TM) Controller - 15D9",
            DriverVersion = "1.41.1379.0",
            DriverDate = new DateOnly(2023, 7, 27),
            DriverProvider = "Intel(R) Corporation",
        };
        var offer = Offer("hp", "1.41.1379.0", "tbt") with { DriverDate = new DateOnly(2023, 7, 27) };

        Assert.Equal(DriverStatus.UpToDate, Assert.Single(ScanEngine.Merge(Sys, [thunderbolt], [offer], []).Devices).Status);
    }

    [Fact]
    public void Newer_date_does_not_beat_a_microsoft_inbox_driver_numbered_higher()
    {
        // The Conexant codec on this PC runs Microsoft's hdaudio.inf 10.0.19041.264 (bound through the
        // compatible ID HDAUDIO\FUNC_01). HP's 8.65.320.20 lists only other boards' SUBSYS for that bus,
        // so Windows would not bind it; the date rule leaves inbox drivers to the version compare.
        var codec = new DeviceInfo
        {
            InstanceId = "codec",
            Name = "High Definition Audio Device",
            DriverVersion = "10.0.19041.264",
            DriverDate = new DateOnly(2020, 5, 9),
            DriverProvider = "Microsoft",
            DriverName = "hdaudio.inf",
        };
        var offer = Offer("hp", "8.65.320.20", "codec") with { DriverDate = new DateOnly(2021, 11, 18) };

        Assert.Equal(DriverStatus.UpToDate, Assert.Single(ScanEngine.Merge(Sys, [codec], [offer], []).Devices).Status);
    }

    [Theory]
    [InlineData("08/13/2024", "2024-01-01", true)]
    [InlineData("2024-08-13", "2024-01-01", true)]
    [InlineData("2024-08-13", "2025-01-01", false)]
    [InlineData("2024-08-13", null, false)]
    public void Date_only_offer_is_compared_with_the_installed_driver_date(string offered, string? installedDate, bool expected)
    {
        // A date read as 2024.8.13 would always beat a dotted version such as 31.0.101.2130.
        var device = new DeviceInfo
        {
            InstanceId = "dev",
            Name = "Device",
            DriverVersion = "31.0.101.2130",
            DriverDate = installedDate is null ? null : DateOnly.Parse(installedDate, System.Globalization.CultureInfo.InvariantCulture),
            DriverProvider = "Intel Corporation",
        };

        var result = ScanEngine.Merge(Sys, [device], [Offer("hp", offered, "dev")], []);

        Assert.Equal(expected ? DriverStatus.UpdateAvailable : DriverStatus.UpToDate, Assert.Single(result.Devices).Status);
    }

    [Fact]
    public void Offer_without_a_driver_date_falls_back_to_the_version()
    {
        var device = new DeviceInfo { InstanceId = "dev", Name = "Device", DriverVersion = "1.0", DriverDate = new DateOnly(2026, 1, 1), DriverProvider = "HP Inc." };

        var result = ScanEngine.Merge(Sys, [device], [Offer("hp", "2.0", "dev")], []);

        Assert.Equal(DriverStatus.UpdateAvailable, Assert.Single(result.Devices).Status);
    }

    // Windows reports this NVIDIA driver as 32.0.15.8157; NVIDIA calls it 581.57.
    private static readonly DeviceInfo NvidiaGpu = new()
    {
        InstanceId = "nv",
        Name = "NVIDIA GeForce RTX 4060",
        DeviceClass = "Display",
        VendorId = "10DE",
        DriverVersion = "32.0.15.8157",
    };

    [Fact]
    public void Nvidia_offers_in_either_numbering_are_ranked_by_the_same_scale()
    {
        // 32.0.15.8195 is NVIDIA's 581.95, newer than the 581.80 the NVIDIA source offers.
        var result = ScanEngine.Merge(Sys, [NvidiaGpu], [Offer("nvidia", "581.80", "nv", newer: true), Offer("mucatalog", "32.0.15.8195", "nv")], []);

        var report = Assert.Single(result.Devices);
        Assert.Equal("mucatalog", report.BestOffer!.SourceId);
        Assert.Equal("nvidia", Assert.Single(report.OtherOffers).SourceId);
    }

    [Theory]
    [InlineData("581.57", DriverStatus.UpToDate)]
    [InlineData("576.02", DriverStatus.UpToDate)]
    [InlineData("590.10", DriverStatus.UpdateAvailable)]
    [InlineData("32.0.15.8157", DriverStatus.UpToDate)]
    [InlineData("32.0.15.9010", DriverStatus.UpdateAvailable)]
    public void Nvidia_version_offered_without_a_source_decision_is_compared_in_one_scheme(string offered, DriverStatus expected)
    {
        var result = ScanEngine.Merge(Sys, [NvidiaGpu], [Offer("hp", offered, "nv")], []);

        Assert.Equal(expected, Assert.Single(result.Devices).Status);
    }

    [Fact]
    public void Other_vendors_four_part_versions_are_not_converted()
    {
        // Read the NVIDIA way, 33.0.15.1000 would be "510.00" and older than "581.57".
        var amd = NvidiaGpu with { VendorId = "1002" };

        var result = ScanEngine.Merge(Sys, [amd], [Offer("hp", "33.0.15.1000", "nv")], []);

        Assert.Equal(DriverStatus.UpdateAvailable, Assert.Single(result.Devices).Status);
    }

    [Theory]
    [InlineData(22)] // disabled in Device Manager
    [InlineData(14)] // restart pending, e.g. right after a driver install
    [InlineData(29)] // disabled by the firmware
    [InlineData(47)] // prepared for safe removal
    public void Device_with_a_driver_and_a_non_driver_problem_is_not_missing_a_driver(int problemCode)
    {
        var entity = new PnpEntityRow(@"PCI\VEN_8086&DEV_24FD\1", "Intel(R) Dual Band Wireless-AC 8265", "Net", "Intel", [@"PCI\VEN_8086&DEV_24FD"], [], problemCode, true);
        var driver = new SignedDriverRow(@"PCI\VEN_8086&DEV_24FD\1", "22.200.0.6", "20230117000000.******+***", "Intel", "oem46.inf");
        var wifi = DeviceMapper.ToDevice(entity, driver);

        // The same driver that is already installed: re-offering it would loop after every install.
        var result = ScanEngine.Merge(Sys, [wifi], [Offer("hp", "22.200.0.6", wifi.InstanceId)], []);

        var report = Assert.Single(result.Devices);
        Assert.Equal(DriverStatus.UpToDate, report.Status);
        Assert.Equal(problemCode, report.Device.ProblemCode);
        Assert.Equal(0, result.MissingCount);
    }

    [Fact]
    public void Device_whose_driver_cannot_start_still_counts_as_missing()
    {
        var entity = new PnpEntityRow(@"PCI\VEN_8086&DEV_24FD\1", "Wi-Fi", "Net", "Intel", [@"PCI\VEN_8086&DEV_24FD"], [], 10, true);
        var driver = new SignedDriverRow(@"PCI\VEN_8086&DEV_24FD\1", "22.200.0.6", null, "Intel", "oem46.inf");

        var result = ScanEngine.Merge(Sys, [DeviceMapper.ToDevice(entity, driver)], [Offer("hp", "22.200.0.6", @"PCI\VEN_8086&DEV_24FD\1")], []);

        Assert.Equal(DriverStatus.MissingWithFix, Assert.Single(result.Devices).Status);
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
