using System.Xml.Linq;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;

namespace DriverUltimator.Tests.Sources.Windows;

public class HpPlatformListTests
{
    private static readonly XDocument PlatformList = XDocument.Parse(Fixture.Read("windows", "hp-platformlist-excerpt.xml"));

    [Fact]
    public void Finds_the_platform_case_insensitively()
    {
        var releases = HpPlatformList.ReleasesFor(PlatformList, "83B2");
        Assert.Contains(releases, r => r is { IsWindows11: false, ReleaseFileName: "22H2", Build: 19045 });
        Assert.Contains(releases, r => r is { IsWindows11: true, ReleaseFileName: "22H2", Build: 22621 });
    }

    [Fact]
    public void Windows_10_22H2_picks_the_22H2_catalog()
    {
        var release = HpPlatformList.Select(HpPlatformList.ReleasesFor(PlatformList, "83b2"), 19045, "22H2");
        Assert.NotNull(release);
        Assert.Equal(new Uri("https://hpia.hpcloud.hp.com/ref/83b2/83b2_64_10.0.22h2.cab"), HpPlatformList.ReferenceUrl("83B2", release));
    }

    [Fact]
    public void Twenty_H2_uses_the_2009_file_name()
    {
        var release = HpPlatformList.Select(HpPlatformList.ReleasesFor(PlatformList, "83b2"), 19042, "20H2");
        Assert.Equal("https://hpia.hpcloud.hp.com/ref/83b2/83b2_64_10.0.2009.cab", HpPlatformList.ReferenceUrl("83b2", release!).AbsoluteUri);
    }

    [Fact]
    public void Windows_11_uses_the_11_0_name_and_falls_back_to_the_closest_lower_release()
    {
        // 23H2 (22631) is not listed for 83b2, so the closest lower Windows 11 release (22H2) is used.
        var release = HpPlatformList.Select(HpPlatformList.ReleasesFor(PlatformList, "83b2"), 22631, "23H2");
        Assert.Equal("https://hpia.hpcloud.hp.com/ref/83b2/83b2_64_11.0.22h2.cab", HpPlatformList.ReferenceUrl("83b2", release!).AbsoluteUri);
    }

    [Fact]
    public void Older_build_than_any_listed_release_finds_nothing()
    {
        Assert.Null(HpPlatformList.Select(HpPlatformList.ReleasesFor(PlatformList, "83b2"), 10240, "1507"));
    }

    [Fact]
    public void Unknown_platform_has_no_releases() =>
        Assert.Empty(HpPlatformList.ReleasesFor(PlatformList, "FFFF"));

    [Theory]
    [InlineData(19044, "21H2")]
    [InlineData(19042, "20H2")]
    [InlineData(19041, "2004")]
    public void A_windows_10_build_older_than_the_only_listed_one_uses_it_when_they_share_a_code_base(int build, string display)
    {
        // Real entry: 8b24 (HP Z6 G5 A) lists Windows 10 22H2 only. 2004 to 22H2 are enablement packages on one
        // code base, so a 21H2 machine (including LTSC 2021) can use the 22H2 catalog.
        var servicing = XDocument.Parse(Fixture.Read("windows", "hp-platformlist-servicing-excerpt.xml"));

        var release = HpPlatformList.Select(HpPlatformList.ReleasesFor(servicing, "8B24"), build, display);

        Assert.Equal("https://hpia.hpcloud.hp.com/ref/8b24/8b24_64_10.0.22h2.cab", HpPlatformList.ReferenceUrl("8B24", release!).AbsoluteUri);
    }

    [Fact]
    public void A_build_on_an_older_code_base_than_any_listed_release_still_finds_nothing()
    {
        // 8d1d lists Windows 11 24H2 and later only; 23H2 is on the older 22621 code base.
        var servicing = XDocument.Parse(Fixture.Read("windows", "hp-platformlist-servicing-excerpt.xml"));

        Assert.Null(HpPlatformList.Select(HpPlatformList.ReleasesFor(servicing, "8d1d"), 22631, "23H2"));
        Assert.Null(HpPlatformList.Select(HpPlatformList.ReleasesFor(servicing, "8b24"), 18363, "1909"));
    }

    [Fact]
    public void Windows_11_24H2_uses_a_25H2_catalog_when_that_is_the_oldest_listed()
    {
        HpOsRelease[] releases = [new(true, "25H2", "25H2", 26200), new(true, "26H2", "26H2", 26300)];

        Assert.Equal("25H2", HpPlatformList.Select(releases, 26100, "24H2")?.ReleaseFileName);
    }
}

public class HpReferenceCatalogTests
{
    private static readonly HpReferenceCatalog Catalog =
        HpReferenceCatalog.Parse(XDocument.Parse(Fixture.Read("windows", "hp-ref-83b2-excerpt.xml")));

    [Fact]
    public void Intel_uhd_620_gets_the_intel_video_softpaq_despite_a_different_subsys()
    {
        var offer = Assert.Single(Catalog.BuildOffers([TestSystems.Uhd620], "hp", "HP official catalog"));

        Assert.Equal("Intel Video Driver and Control Panel", offer.Title);
        Assert.Equal("31.0.101.2130", offer.Version);
        Assert.Equal("31.0.101.2130", offer.ComparableVersion);
        Assert.Equal("Graphics", offer.Category);
        Assert.False(offer.IsFirmware);
        Assert.Equal(TestSystems.Uhd620.InstanceId, offer.DeviceInstanceId);
        Assert.Equal(new DateOnly(2024, 11, 12), offer.ReleaseDate);
        Assert.Equal(new Uri("https://ftp.hp.com/pub/softpaq/sp155001-155500/sp155151.html"), offer.DetailsUrl);

        var download = offer.Download!;
        Assert.Equal(new Uri("https://ftp.hp.com/pub/softpaq/sp155001-155500/sp155151.exe"), download.Url);
        Assert.Equal("sp155151.exe", download.FileName);
        Assert.Equal("BCD8788FB01247044A6C0DBCB11E81B09BE0A7499867EA903EA0D3DB7CD0C06A", download.Sha256);
        Assert.Equal(469045424, download.SizeBytes);
        Assert.Equal("HP Inc.", download.ExpectedSigner);

        Assert.Equal(InstallMethod.HpSoftPaq, offer.Install.Method);
        Assert.Equal("HPUP.exe", offer.Install.Arguments);
    }

    [Fact]
    public void Acpi_and_hid_ids_match_by_prefix()
    {
        var button = TestSystems.Device("button", @"ACPI\HPQ6001", @"*HPQ6001");
        var touchpad = TestSystems.Device("touchpad", @"HID\SYNA3062&COL01", @"HID\SYNA3062");
        var offers = Catalog.BuildOffers([button, touchpad], "hp", "HP");

        Assert.Equal("HP Wireless Button Driver", offers.Single(o => o.DeviceInstanceId == "button").Title);
        Assert.Contains(offers, o => o.DeviceInstanceId == "touchpad");
    }

    [Fact]
    public void Offer_carries_the_catalog_driver_date()
    {
        var button = TestSystems.Device("button", @"ACPI\HPQ6001", @"*HPQ6001");

        var offer = Assert.Single(Catalog.BuildOffers([button], "hp", "HP"));

        Assert.Equal("2.1.17.45138", offer.Version);
        Assert.Equal(new DateOnly(2022, 6, 14), offer.DriverDate);
    }

    [Fact]
    public void Audio_bus_must_match_so_the_right_driver_version_is_used()
    {
        var codec = TestSystems.Device("codec", @"HDAUDIO\FUNC_01&VEN_14F1&DEV_2008&SUBSYS_103C83B2&REV_1001");
        var offer = Assert.Single(Catalog.BuildOffers([codec], "hp", "HP"));
        Assert.Equal("8.65.320.20", offer.ComparableVersion);
    }

    [Fact]
    public void Solutions_that_match_no_present_device_are_left_out()
    {
        var offers = Catalog.BuildOffers([TestSystems.Uhd620], "hp", "HP");
        Assert.DoesNotContain(offers, o => o.IsFirmware);
        Assert.Empty(Catalog.BuildOffers([TestSystems.Device("x", @"PCI\VEN_1234&DEV_5678")], "hp", "HP"));
    }

    [Fact]
    public void Exact_subsys_line_wins_over_a_sibling_boards_line()
    {
        var doc = XDocument.Parse("""
            <ImagePal>
              <Devices>
                <Device><DeviceId>PCI\VEN_8086&amp;DEV_24FD&amp;SUBSYS_00108086</DeviceId><DriverVersion>20.70.32.1</DriverVersion>
                  <Solutions><UpdateInfo IdRef="spExact" /></Solutions></Device>
                <Device><DeviceId>PCI\VEN_8086&amp;DEV_24FD&amp;SUBSYS_11108086</DeviceId><DriverVersion>19.0.0.0</DriverVersion>
                  <Solutions><UpdateInfo IdRef="spSibling" /></Solutions></Device>
              </Devices>
              <Solutions>
                <UpdateInfo><Id>spExact</Id><Name>Exact</Name><Category>Driver - Network</Category><Version>1</Version><Url>ftp.hp.com/a.exe</Url></UpdateInfo>
                <UpdateInfo><Id>spSibling</Id><Name>Sibling</Name><Category>Driver - Network</Category><Version>1</Version><Url>ftp.hp.com/b.exe</Url></UpdateInfo>
              </Solutions>
            </ImagePal>
            """);
        var wifi = TestSystems.Device("wifi", @"PCI\VEN_8086&DEV_24FD&SUBSYS_00108086&REV_78");

        var offer = Assert.Single(HpReferenceCatalog.Parse(doc).BuildOffers([wifi], "hp", "HP"));
        Assert.Equal("Exact", offer.Title);
        Assert.Equal("Network", offer.Category);
    }

    [Fact]
    public void A_firmware_flasher_filed_as_a_driver_is_firmware()
    {
        // Real lines from 8808 (Windows 10 22H2): HP files the ELAN firmware flasher under "Driver - Keyboard, Mouse
        // and Input Devices" and gives its line a higher driver version than the sensor driver itself, so the scan
        // would rank the flasher as the best "driver" for the fingerprint reader.
        var catalog = HpReferenceCatalog.Parse(XDocument.Parse(Fixture.Read("windows", "hp-ref-8808-elan-fingerprint-excerpt.xml")));
        var sensor = TestSystems.Device("fingerprint", @"USB\VID_04F3&PID_0C5E&REV_0300", @"USB\VID_04F3&PID_0C5E");

        var offers = catalog.BuildOffers([sensor], "hp", "HP");

        var flasher = offers.Single(o => o.Title == "ELAN 80ST Fingerprint Firmware Update Utility");
        Assert.Equal("5.2.3147.10209", flasher.ComparableVersion);
        Assert.True(flasher.IsFirmware);
        Assert.False(offers.Single(o => o.Title == "ELAN Fingerprint Sensor Driver").IsFirmware);
    }

    [Fact]
    public void A_line_for_the_devices_own_revision_wins_over_another_revisions_line()
    {
        // Real 8462 (Windows 10 22H2) lines: HP gives the REV_0001 Intel 8265 Bluetooth radio the 22.150 driver
        // and the REV_0010 one the 23.60 driver.
        var catalog = HpReferenceCatalog.Parse(XDocument.Parse(Fixture.Read("windows", "hp-ref-8462-bluetooth-rev-excerpt.xml")));
        var rev1 = TestSystems.Device("rev1", @"USB\VID_8087&PID_0A2B&REV_0001", @"USB\VID_8087&PID_0A2B");
        var rev10 = TestSystems.Device("rev10", @"USB\VID_8087&PID_0A2B&REV_0010", @"USB\VID_8087&PID_0A2B");
        var unknown = TestSystems.Device("rev2", @"USB\VID_8087&PID_0A2B&REV_0002", @"USB\VID_8087&PID_0A2B");

        var offers = catalog.BuildOffers([rev1, rev10, unknown], "hp", "HP");

        Assert.Equal("22.150.0.6", offers.Single(o => o.DeviceInstanceId == "rev1").ComparableVersion);
        Assert.Equal("23.60.0.1", offers.Single(o => o.DeviceInstanceId == "rev10").ComparableVersion);
        Assert.Equal(2, offers.Count(o => o.DeviceInstanceId == "rev2"));
    }

    [Theory]
    [InlineData(@"USB\VID_8087&PID_0A2B&REV_0010", "0010")]
    [InlineData(@"PCI\VEN_10EC&DEV_8168&SUBSYS_8B5F103C&rev_1a", "1A")]
    [InlineData(@"ACP\DEVTYPE_0002&DEVREV_0000&VEN_1022&DEV_15E2&SUBSYS_103C8A21", null)]
    [InlineData(@"PCI\VEN_8086&DEV_8C3A", null)]
    public void Revision_is_read_from_the_rev_part_only(string id, string? expected) =>
        Assert.Equal(expected, HpReferenceCatalog.RevisionOf(id));

    [Fact]
    public void A_replaced_softpaq_still_serves_hardware_its_replacement_does_not_list()
    {
        // 83B2: sp113523 replaces sp91849, but HP still points the older Synaptics touchpads at sp91849.
        var catalog = HpReferenceCatalog.Parse(XDocument.Parse(Fixture.Read("search", "hp-ref-83b2-10.0.22h2-supersedence.xml")));
        var older = TestSystems.Device("older", @"ACPI\SYN3069", @"*SYN3069");
        var newer = TestSystems.Device("newer", @"ACPI\SYN3071", @"*SYN3071");

        var offers = catalog.BuildOffers([older, newer], "hp", "HP");

        Assert.Equal("sp91849.exe", offers.Single(o => o.DeviceInstanceId == "older").Download!.FileName);
        Assert.Equal("sp113523.exe", offers.Single(o => o.DeviceInstanceId == "newer").Download!.FileName);
    }

    [Fact]
    public void A_device_matching_a_softpaq_and_its_replacement_gets_only_the_replacement()
    {
        // The Supersedes attribute can name several SoftPaqs ("sp160309,sp157181" on 8de5).
        var doc = XDocument.Parse("""
            <ImagePal>
              <Devices>
                <Device><DeviceId>PCI\VEN_8086&amp;DEV_24FD&amp;SUBSYS_11108086</DeviceId><DriverVersion>20.0.0.1</DriverVersion>
                  <Solutions><UpdateInfo IdRef="spOld" /></Solutions></Device>
                <Device><DeviceId>PCI\VEN_8086&amp;DEV_24FD&amp;SUBSYS_22208086</DeviceId><DriverVersion>19.0.0.1</DriverVersion>
                  <Solutions><UpdateInfo IdRef="spNew" /></Solutions></Device>
              </Devices>
              <Solutions>
                <UpdateInfo><Id>spOld</Id><Name>Old</Name><Category>Driver - Network</Category><Version>1</Version><Url>ftp.hp.com/a.exe</Url></UpdateInfo>
                <UpdateInfo Supersedes="spOther, spOld"><Id>spNew</Id><Name>New</Name><Category>Driver - Network</Category><Version>2</Version><Url>ftp.hp.com/b.exe</Url></UpdateInfo>
              </Solutions>
            </ImagePal>
            """);
        var catalog = HpReferenceCatalog.Parse(doc);
        var wifi = TestSystems.Device("wifi", @"PCI\VEN_8086&DEV_24FD&SUBSYS_00108086&REV_78");

        Assert.Equal("New", Assert.Single(catalog.BuildOffers([wifi], "hp", "HP")).Title);
        Assert.DoesNotContain("spOld", catalog.Retired);
    }

    [Fact]
    public void A_supersedes_loop_does_not_hide_the_live_softpaq()
    {
        // 8861 Windows 11 25H2: live sp165553 supersedes sp162877, and sp162877 names sp165553 back.
        var catalog = HpReferenceCatalog.Parse(XDocument.Parse(Fixture.Read("windows", "hp-ref-8861-supersedes-loop-excerpt.xml")));
        var bluetooth = TestSystems.Device("bt", @"USB\VID_0E8D&PID_1EDE&REV_0100&MI_00", @"USB\VID_0E8D&PID_1EDE&MI_00");

        Assert.Empty(catalog.Successors);
        Assert.Equal("Mediatek Bluetooth Driver", Assert.Single(catalog.BuildOffers([bluetooth], "hp", "HP")).Title);
        Assert.Single(catalog.AllOffers("hp", "HP"));
    }

    [Theory]
    [InlineData("Driver - Graphics", "Graphics")]
    [InlineData("Driver - Keyboard, Mouse and Input Devices", "Keyboard, Mouse and Input Devices")]
    [InlineData("BIOS", "BIOS")]
    [InlineData("Firmware", "Firmware")]
    public void Categories_are_normalised(string raw, string expected) =>
        Assert.Equal(expected, HpReferenceCatalog.NormalizeCategory(raw));
}

public class HpCatalogSourceTests
{
    [Theory]
    [InlineData("HP", true)]
    [InlineData("Hewlett-Packard", true)]
    [InlineData("HP Inc.", true)]
    [InlineData("Dell Inc.", false)]
    [InlineData("HPE something", false)]
    [InlineData(null, false)]
    public void Applies_to_hp_machines_only(string? manufacturer, bool expected)
    {
        var source = new HpCatalogSource(new HttpClient(new FakeHttpHandler()), new FakeProcessRunner(), NullAppLog.Instance, Path.GetTempPath());
        Assert.Equal(expected, source.IsSupported(TestSystems.HpEliteBook840G5 with { Manufacturer = manufacturer }));
        Assert.False(source.IsSupported(TestSystems.HpEliteBook840G5 with { Os = OsFamily.Linux }));
    }

    [Fact]
    public async Task End_to_end_against_fixture_catalogs()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler()
            .Add("https://hpia.hpcloud.hp.com/ref/platformList.cab", Fixture.Read("windows", "hp-platformlist-excerpt.xml"))
            .Add("https://hpia.hpcloud.hp.com/ref/83b2/83b2_64_10.0.22h2.cab", Fixture.Read("windows", "hp-ref-83b2-excerpt.xml"));
        var source = new HpCatalogSource(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path);

        var offers = await source.FindOffersAsync(TestSystems.HpEliteBook840G5, [TestSystems.Uhd620], null, TestContext.Current.CancellationToken);

        Assert.Equal("Intel Video Driver and Control Panel", Assert.Single(offers).Title);
        Assert.Equal("hp", offers[0].SourceId);
        Assert.Equal("HP official catalog", offers[0].SourceName);
    }
}
