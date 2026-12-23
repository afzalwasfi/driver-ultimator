using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;

namespace DriverUltimator.Tests.Sources.Windows;

public class DellCatalogTests
{
    private const string IndexFixture = "dell-catalogindexpc-excerpt.utf16.xml";
    private const string ModelFixture = "dell-latitude-081c-excerpt.utf16.xml";
    private const string SearchIndexFixture = "dell-catalogindex-search-excerpt.utf16.xml";
    private const string RenamedBluetoothFixture = "dell-xps-0a43-bluetooth-renamed.utf16.xml";

    // Real XPS 13 9310 packages: three Killer Wi-Fi bundles (G6M69, RCKC9, X6C88), Intel Wi-Fi 8YGJM and the
    // Intel ME installer M6WYJ, with their PCI lists trimmed to the IDs the tests use.
    private const string WifiAndMeFixture = "dell-xps-0a43-wifi-me-excerpt.utf16.xml";

    private static readonly SystemInfo Latitude7490 = TestSystems.HpEliteBook840G5 with
    {
        Manufacturer = "Dell Inc.",
        Model = "Latitude 7490",
        SystemSku = "081C",
        BaseboardProduct = null,
    };

    private static readonly SystemInfo Xps9310OnWindows11 = Latitude7490 with { Model = "XPS 13 9310", SystemSku = "0A43", WindowsBuild = 22631 };

    private static DeviceInfo DellUhd620() => TestSystems.Uhd620 with
    {
        InstanceId = @"PCI\VEN_8086&DEV_5917&SUBSYS_087A1028&REV_07\3&1",
        HardwareIds = [@"PCI\VEN_8086&DEV_5917&SUBSYS_087A1028&REV_07", @"PCI\VEN_8086&DEV_5917&SUBSYS_087A1028"],
    };

    private static async Task<List<DellComponent>> ComponentsAsync()
    {
        var list = new List<DellComponent>();
        await using var stream = File.OpenRead(Fixture.PathOf("windows", ModelFixture));
        await foreach (var e in DellCatalog.StreamElementsAsync(stream, "SoftwareComponent", TestContext.Current.CancellationToken))
        {
            list.Add(DellCatalog.ParseComponent(e)!);
        }

        return list;
    }

    [Fact]
    public void Fixtures_are_utf16_like_dells_own_files()
    {
        var bytes = File.ReadAllBytes(Fixture.PathOf("windows", ModelFixture));
        Assert.Equal([0xFF, 0xFE], bytes[..2]);
    }

    [Fact]
    public async Task Finds_the_model_catalog_in_the_index_by_system_sku()
    {
        DellModelCatalogRef? found = null;
        await using var stream = File.OpenRead(Fixture.PathOf("windows", IndexFixture));
        await foreach (var group in DellCatalog.StreamElementsAsync(stream, "GroupManifest", TestContext.Current.CancellationToken))
        {
            found ??= DellCatalog.ModelFromGroupManifest(group, "081c");
        }

        Assert.NotNull(found);
        Assert.Equal("FOLDER15369392M/1/Latitude_081C.cab", found.Path);
        Assert.Equal("44596f03fa30cf6c3ead9f1a175b0bf626f6a284d5483a6f0216d88af8f6bac5", found.Sha256);
        Assert.Contains("Latitude 7490", found.Name, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parses_components_with_hashes_and_devices()
    {
        var gfx = (await ComponentsAsync()).Single(c => c.ReleaseId == "VVW29");

        Assert.Equal("Intel HD Graphics Driver", gfx.Name);
        Assert.Equal("DRVR", gfx.ComponentType);
        Assert.Equal("Video", gfx.Category);
        Assert.Equal("23.20.16.4973", gfx.VendorVersion);
        Assert.Equal(new DateOnly(2018, 4, 24), gfx.ReleaseDate);
        Assert.Equal("b06f5e5e86f551f496d2b01d7f46a138de34e58d6bacbaa63f1ac46600d3c8d3", gfx.Sha256);
        Assert.Contains(gfx.Pci, p => p is { VendorId: "8086", DeviceId: "5917", SubVendorId: "1028", SubDeviceId: "087A" });
        Assert.Contains(gfx.OperatingSystems, o => o is { OsCode: "W10P4", Arch: "x64", MajorVersion: "10" });
    }

    [Fact]
    public async Task Pci_match_honours_the_subsystem_and_treats_empty_ones_as_wildcards()
    {
        var gfx = (await ComponentsAsync()).Single(c => c.ReleaseId == "VVW29");

        Assert.True(DellCatalog.Matches(gfx, new ParsedDevice(DellUhd620())));
        Assert.True(DellCatalog.Matches(gfx, new ParsedDevice(TestSystems.Uhd620))); // "8086:5917" with empty subsystem
        var strict = gfx with { Pci = gfx.Pci.Where(p => p.SubVendorId is not null).ToList() };
        Assert.False(DellCatalog.Matches(strict, new ParsedDevice(TestSystems.Uhd620)));
        Assert.True(DellCatalog.Matches(strict, new ParsedDevice(DellUhd620())));
    }

    [Fact]
    public async Task Pnp_ids_match_usb_and_acpi_style_devices()
    {
        var components = await ComponentsAsync();
        var dockAudio = components.Single(c => c.ReleaseId == "DTW9T");
        var touchpad = components.Single(c => c.ReleaseId == "772KW");

        Assert.True(DellCatalog.Matches(dockAudio, new ParsedDevice(TestSystems.Device("a", @"USB\VID_0BDA&PID_4014&REV_0001&MI_00"))));
        Assert.False(DellCatalog.Matches(dockAudio, new ParsedDevice(TestSystems.Device("a", @"USB\VID_0BDA&PID_5555"))));
        Assert.True(DellCatalog.Matches(touchpad, new ParsedDevice(TestSystems.Device("t", @"HID\DLL07A9&COL01"))));
        Assert.True(DellCatalog.Matches(touchpad, new ParsedDevice(TestSystems.Device("t", @"ACPI\DLL07A9"))));
        Assert.False(DellCatalog.Matches(touchpad, new ParsedDevice(TestSystems.Device("t", @"ACPI\DLL07A90"))));
    }

    [Fact]
    public async Task Dch_drivers_match_devices_by_the_hardware_ids_of_their_base_infs()
    {
        // Four Intel Bluetooth packages of the XPS 13 9310 catalog; all but 562FN are DCH drivers.
        var components = new List<DellComponent>();
        await using (var stream = File.OpenRead(Fixture.PathOf("search", RenamedBluetoothFixture)))
        {
            await foreach (var e in DellCatalog.StreamElementsAsync(stream, "SoftwareComponent", TestContext.Current.CancellationToken))
            {
                components.Add(DellCatalog.ParseComponent(e)!);
            }
        }

        var newest = components.Single(c => c.ReleaseId == "V7DPV");
        var older = components.Single(c => c.ReleaseId == "XJFW3");
        var ax201 = new ParsedDevice(TestSystems.Device("bt", @"USB\VID_8087&PID_0026&REV_0002"));
        var intel8265 = new ParsedDevice(TestSystems.Device("bt", @"USB\VID_8087&PID_0A2B&REV_0010"));
        var be200 = new ParsedDevice(TestSystems.Device("bt", @"PCI\VEN_8086&DEV_E476&SUBSYS_01118086&REV_00"));

        Assert.True(DellCatalog.Matches(newest, ax201));
        Assert.True(DellCatalog.Matches(newest, be200));
        Assert.False(DellCatalog.Matches(newest, intel8265));
        Assert.True(DellCatalog.Matches(older, intel8265));
        Assert.False(DellCatalog.Matches(older, be200));
    }

    [Fact]
    public void Acpi_ids_of_dch_drivers_match_and_extension_and_component_infs_do_not()
    {
        var component = DellCatalog.ParseComponent(XElement.Parse("""
            <SoftwareComponent releaseID="X" vendorVersion="1.0" path="p/x.exe">
              <SupportedDCHDevices>
                <Device componentID="1" infType="base"><Generic>ACPI\INT33E0</Generic><Generic>IBTSERIALBUS\UART_H4</Generic></Device>
                <Device componentID="1" infType="extension" id="{5AFF9434-8CF0-4FBA-AA68-6669000CB34A}"><PCIInfo deviceID="2723" vendorID="8086" subDeviceID="" subVendorID="" /></Device>
                <Device componentID="1" infType="component"><Generic>USB\VID_0BDA&amp;PID_4014</Generic></Device>
              </SupportedDCHDevices>
            </SoftwareComponent>
            """))!;

        Assert.True(DellCatalog.Matches(component, new ParsedDevice(TestSystems.Device("u", @"ACPI\INT33E0"))));
        Assert.False(DellCatalog.Matches(component, new ParsedDevice(TestSystems.Device("u", @"ACPI\INT33E01"))));
        Assert.False(DellCatalog.Matches(component, new ParsedDevice(TestSystems.Device("w", @"PCI\VEN_8086&DEV_2723&SUBSYS_00808086"))));
        Assert.False(DellCatalog.Matches(component, new ParsedDevice(TestSystems.Device("a", @"USB\VID_0BDA&PID_4014"))));
    }

    [Fact]
    public async Task Scan_offers_the_newest_dch_driver_for_each_device()
    {
        using var dir = new TempDir();
        var source = await XpsSourceAsync(dir, Fixture.PathOf("search", RenamedBluetoothFixture));

        var offers = await source.FindOffersAsync(
            Xps9310OnWindows11,
            [TestSystems.Device("ax201", @"USB\VID_8087&PID_0026&REV_0002"), TestSystems.Device("8265", @"USB\VID_8087&PID_0A2B&REV_0010")],
            null,
            TestContext.Current.CancellationToken);

        // Before DCH device lists were read, only the older non-DCH 562FN (21.110.0.3) matched either device.
        Assert.Equal(
            [("8265", "22.200.0.2"), ("ax201", "24.40.0.3")],
            offers.Select(o => (o.DeviceInstanceId, o.Version)).OrderBy(t => t.DeviceInstanceId, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Killer_wifi_on_the_newest_driver_is_up_to_date_although_the_bundle_numbers_higher()
    {
        using var dir = new TempDir();
        var source = await XpsSourceAsync(dir, Fixture.PathOf("windows", WifiAndMeFixture));
        var ax1650 = TestSystems.Device("ax1650", @"PCI\VEN_8086&DEV_A0F0&SUBSYS_16511A56&REV_20") with { DriverVersion = "24.40.0.4" };

        var offer = Assert.Single(await source.FindOffersAsync(Xps9310OnWindows11, [ax1650], null, TestContext.Current.CancellationToken));
        var upToDate = ScanEngine.Merge(Xps9310OnWindows11, [ax1650], [offer], []);
        var olderDriver = ax1650 with { DriverVersion = "24.20.0.4" };
        var outdated = ScanEngine.Merge(Xps9310OnWindows11, [olderDriver], [offer], []);

        // G6M69 is "Intel Killer ... Wi-Fi Controller Driver" 40.26.403.22335; its base INF is driver 24.40.0.4.
        Assert.Equal(("Dell Update Package G6M69", "40.26.403.22335", "24.40.0.4"), (offer.Description, offer.Version, offer.ComparableVersion));
        Assert.Equal(DriverStatus.UpToDate, Assert.Single(upToDate.Devices).Status);
        Assert.Equal(DriverStatus.UpdateAvailable, Assert.Single(outdated.Devices).Status);
    }

    [Fact]
    public async Task Management_engine_is_compared_by_the_driver_each_device_gets()
    {
        using var dir = new TempDir();
        var source = await XpsSourceAsync(dir, Fixture.PathOf("windows", WifiAndMeFixture));
        var heci = TestSystems.Device("heci", @"PCI\VEN_8086&DEV_A0E0&SUBSYS_0A431028&REV_20") with { DriverVersion = "2603.9.4.0" };
        var sol = TestSystems.Device("sol", @"PCI\VEN_8086&DEV_A0E3&SUBSYS_0A431028&REV_20") with { DriverVersion = "2543.9.0.0" };

        var offers = await source.FindOffersAsync(Xps9310OnWindows11, [heci, sol], null, TestContext.Current.CancellationToken);
        var result = ScanEngine.Merge(Xps9310OnWindows11, [heci, sol], offers, []);

        // M6WYJ, "Intel Management Engine Components Installer" 2613.9.28.0, installs driver 2603.9.4.0 for
        // the ME interface and 2543.9.0.0 for the serial-over-LAN port.
        Assert.Equal(
            [("heci", "2613.9.28.0", "2603.9.4.0"), ("sol", "2613.9.28.0", "2543.9.0.0")],
            offers.Select(o => (o.DeviceInstanceId, o.Version, o.ComparableVersion)).OrderBy(t => t.DeviceInstanceId, StringComparer.Ordinal));
        Assert.All(result.Devices, d => Assert.Equal(DriverStatus.UpToDate, d.Status));
    }

    [Fact]
    public async Task Killer_and_intel_packages_for_one_device_are_ranked_by_driver_version_then_date()
    {
        var components = new List<DellComponent>();
        await using (var stream = File.OpenRead(Fixture.PathOf("windows", WifiAndMeFixture)))
        {
            await foreach (var e in DellCatalog.StreamElementsAsync(stream, "SoftwareComponent", TestContext.Current.CancellationToken))
            {
                components.Add(DellCatalog.ParseComponent(e)!);
            }
        }

        var killer1550 = new ParsedDevice(TestSystems.Device("wifi", @"PCI\VEN_8086&DEV_02F0&SUBSYS_15511A56&REV_00"));
        DriverOffer OfferFor(string releaseId)
        {
            var c = components.Single(c => c.ReleaseId == releaseId);
            Assert.True(DellCatalog.Matches(c, killer1550));
            return DellCatalog.ToOffer(c, "wifi", "dell", "Dell", DellCatalog.DriverVersionFor(c, killer1550));
        }

        // Killer RCKC9 (bundle 40.26.107.2027, February 10) and Intel 8YGJM (24.20.0.4, February 23) both
        // install driver 24.20.0.4, so the later release wins; Killer X6C88 (36.25.3250) installs only 23.160.0.4.
        var tie = Assert.Single(WindowsCatalogHelpers.NewestPerDevice([OfferFor("RCKC9"), OfferFor("8YGJM")]));
        var byDriver = Assert.Single(WindowsCatalogHelpers.NewestPerDevice([OfferFor("X6C88"), OfferFor("8YGJM")]));
        var newerKiller = Assert.Single(WindowsCatalogHelpers.NewestPerDevice([OfferFor("G6M69"), OfferFor("8YGJM")]));

        Assert.Equal(("Dell Update Package 8YGJM", "24.20.0.4"), (tie.Description, tie.EffectiveVersion));
        Assert.Equal("Dell Update Package 8YGJM", byDriver.Description);
        Assert.Equal(("Dell Update Package G6M69", "24.40.0.4"), (newerKiller.Description, newerKiller.EffectiveVersion));
    }

    /// <summary>A Dell source whose XPS 13 9310 catalog is <paramref name="modelCatalog"/>.</summary>
    private static async Task<DellCatalogSource> XpsSourceAsync(TempDir dir, string modelCatalog)
    {
        var modelBytes = await File.ReadAllBytesAsync(modelCatalog, TestContext.Current.CancellationToken);
        var index = Fixture.Read("search", SearchIndexFixture);
        var at = index.IndexOf("XPS_Notebook_0A43.cab", StringComparison.Ordinal);
        const string Marker = "<Hash algorithm=\"SHA256\">";
        var start = index.IndexOf(Marker, at, StringComparison.Ordinal) + Marker.Length;
        index = index.Replace(index[start..index.IndexOf('<', start)], Convert.ToHexString(SHA256.HashData(modelBytes)).ToLowerInvariant(), StringComparison.Ordinal);
        var handler = new FakeHttpHandler()
            .Add("https://downloads.dell.com/catalog/CatalogIndexPC.cab", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(index)).ToArray())
            .Add("https://downloads.dell.com/FOLDER15369392M/1/XPS_Notebook_0A43.cab", modelBytes);
        return new DellCatalogSource(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path);
    }

    [Fact]
    public async Task Only_drivers_bios_and_firmware_for_windows_10_x64_apply()
    {
        var components = await ComponentsAsync();

        Assert.True(DellCatalog.AppliesTo(components.Single(c => c.ReleaseId == "VVW29"), Latitude7490));
        Assert.False(DellCatalog.AppliesTo(components.Single(c => c.ComponentType == "APAC"), Latitude7490));
        Assert.False(DellCatalog.AppliesTo(components.Single(c => c.ReleaseId == "VVW29"), Latitude7490 with { Architecture = "arm64" }));
        Assert.True(DellCatalog.AppliesTo(components.Single(c => c.ComponentType == "BIOS"), Latitude7490));
    }

    [Fact]
    public void Windows_11_only_packages_are_not_offered_on_windows_10()
    {
        var win11Only = new DellComponent("X", "X", "DRVR", "Video", "1.0", null, "p/x.exe", null, null, null, null, [], [],
            [new DellOs("W21P4", "x64", "10", "Windows 11")], null);

        Assert.False(DellCatalog.AppliesTo(win11Only, Latitude7490));
        Assert.True(DellCatalog.AppliesTo(win11Only, Latitude7490 with { WindowsBuild = 22631 }));
    }

    [Fact]
    public async Task Offer_uses_sha256_and_the_dell_update_package_installer()
    {
        var gfx = (await ComponentsAsync()).Single(c => c.ReleaseId == "VVW29");
        var offer = DellCatalog.ToOffer(gfx, "gpu", "dell", "Dell official catalog");

        Assert.Equal(new Uri("https://downloads.dell.com/FOLDER04882972M/5/Intel-HD-Graphics-Driver_VVW29_WIN_23.20.16.4973_A05_02.EXE"), offer.Download!.Url);
        Assert.Equal("b06f5e5e86f551f496d2b01d7f46a138de34e58d6bacbaa63f1ac46600d3c8d3", offer.Download.Sha256);
        Assert.Null(offer.Download.Md5);
        Assert.Equal("Dell", offer.Download.ExpectedSigner);
        Assert.Equal("23.20.16.4973", offer.Version);
        Assert.Equal(InstallMethod.DellUpdatePackage, offer.Install.Method);
        Assert.Equal([2], offer.Install.RebootExitCodes);
        Assert.Equal(new Uri("https://www.dell.com/support/home/us/en/19/Drivers/DriversDetails?driverId=VVW29"), offer.DetailsUrl);
        Assert.False(offer.IsFirmware);
    }

    [Fact]
    public void Md5_is_used_only_when_nothing_stronger_exists()
    {
        var old = new DellComponent("X", "X", "FRMW", "", "1.0", null, "p/x.exe", null, null, null, "abc", [], [], [], null);
        var offer = DellCatalog.ToOffer(old, "d", "dell", "Dell");
        Assert.Equal("abc", offer.Download!.Md5);
        Assert.True(offer.IsFirmware);
        Assert.Equal("Firmware", offer.Category);
    }

    [Theory]
    [InlineData("September 01, 2025", 2025, 9, 1)]
    [InlineData("December 21,2026", 2026, 12, 21)]
    public void Reads_dell_release_dates(string text, int y, int m, int d) =>
        Assert.Equal(new DateOnly(y, m, d), DellCatalog.ParseReleaseDate(text));

    [Fact]
    public async Task End_to_end_against_fixture_catalogs()
    {
        using var dir = new TempDir();
        var modelBytes = await File.ReadAllBytesAsync(Fixture.PathOf("windows", ModelFixture), TestContext.Current.CancellationToken);

        // The index names the model cab's SHA-256; point it at the fixture's own hash.
        var index = Fixture.Read("windows", IndexFixture).Replace(
            "44596f03fa30cf6c3ead9f1a175b0bf626f6a284d5483a6f0216d88af8f6bac5",
            Convert.ToHexString(SHA256.HashData(modelBytes)).ToLowerInvariant(),
            StringComparison.Ordinal);
        var handler = new FakeHttpHandler()
            .Add("https://downloads.dell.com/catalog/CatalogIndexPC.cab", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(index)).ToArray())
            .Add("https://downloads.dell.com/FOLDER15369392M/1/Latitude_081C.cab", modelBytes);
        var source = new DellCatalogSource(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path);

        var offers = await source.FindOffersAsync(Latitude7490, [DellUhd620(), TestSystems.Device("x", @"PCI\VEN_1234&DEV_0001")], null, TestContext.Current.CancellationToken);

        var offer = Assert.Single(offers);
        Assert.Equal("Intel HD Graphics Driver", offer.Title);
        Assert.Equal(DellUhd620().InstanceId, offer.DeviceInstanceId);

        // A package from before DCH drivers names no driver version, so its own version is compared.
        Assert.Null(offer.ComparableVersion);
    }

    [Fact]
    public async Task Model_cab_with_a_wrong_hash_is_refused()
    {
        using var dir = new TempDir();
        var index = await File.ReadAllBytesAsync(Fixture.PathOf("windows", IndexFixture), TestContext.Current.CancellationToken);
        var handler = new FakeHttpHandler()
            .Add("https://downloads.dell.com/catalog/CatalogIndexPC.cab", index)
            .Add("https://downloads.dell.com/FOLDER15369392M/1/Latitude_081C.cab", "<Manifest/>");
        var source = new DellCatalogSource(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.FindOffersAsync(Latitude7490, [DellUhd620()], null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Applies_to_dell_only()
    {
        var source = new DellCatalogSource(new HttpClient(new FakeHttpHandler()), new FakeProcessRunner(), NullAppLog.Instance, Path.GetTempPath());
        Assert.True(source.IsSupported(Latitude7490));
        Assert.False(source.IsSupported(TestSystems.HpEliteBook840G5));
        Assert.False(source.IsSupported(Latitude7490 with { Os = OsFamily.Linux }));
    }

    [Fact]
    public void Index_entry_for_an_unknown_sku_is_not_found() =>
        Assert.Null(DellCatalog.ModelFromGroupManifest(XDocument.Parse("<GroupManifest><Model systemID=\"0001\"/></GroupManifest>").Root!, "081C"));
}
