using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;

namespace DriverUltimator.Tests.Sources.Windows;

public class DellCatalogTests
{
    private const string IndexFixture = "dell-catalogindexpc-excerpt.utf16.xml";
    private const string ModelFixture = "dell-latitude-081c-excerpt.utf16.xml";

    private static readonly SystemInfo Latitude7490 = TestSystems.HpEliteBook840G5 with
    {
        Manufacturer = "Dell Inc.",
        Model = "Latitude 7490",
        SystemSku = "081C",
        BaseboardProduct = null,
    };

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
