using System.Security.Cryptography;
using System.Text;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;
using DriverUltimator.Core.Sources.Windows;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.Search;

public class DellModelCatalogTests
{
    private const string IndexUrl = "https://downloads.dell.com/catalog/CatalogIndexPC.cab";
    private const string Xps9310Url = "https://downloads.dell.com/FOLDER15369392M/1/XPS_Notebook_0A43.cab";
    private const string IndexFixture = "dell-catalogindex-search-excerpt.utf16.xml";
    private const string ModelFixture = "dell-xps-0a43-excerpt.utf16.xml";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Utf16(string xml) => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(xml)];

    /// <summary>The index excerpt, with the XPS 13 9310 catalog's SHA-256 pointed at the model fixture.</summary>
    private static byte[] IndexFor(byte[] modelCatalog)
    {
        var index = Fixture.Read("search", IndexFixture);
        var original = IndexSha256Of(index, "XPS_Notebook_0A43.cab");
        return Utf16(index.Replace(original, Convert.ToHexString(SHA256.HashData(modelCatalog)).ToLowerInvariant(), StringComparison.Ordinal));
    }

    private static string IndexSha256Of(string index, string cabName)
    {
        var at = index.IndexOf(cabName, StringComparison.Ordinal);
        const string marker = "<Hash algorithm=\"SHA256\">";
        var start = index.IndexOf(marker, at, StringComparison.Ordinal) + marker.Length;
        return index[start..index.IndexOf('<', start)];
    }

    private static (DellModelCatalog Catalog, FakeHttpHandler Http) Create(TempDir dir)
    {
        var model = File.ReadAllBytes(Fixture.PathOf("search", ModelFixture));
        var handler = new FakeHttpHandler()
            .Add(IndexUrl, IndexFor(model))
            .Add(Xps9310Url, model);
        return (new DellModelCatalog(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path), handler);
    }

    private static async Task<ModelMatch> Xps9310Async(DellModelCatalog catalog) =>
        Assert.Single(await catalog.FindModelsAsync("0A43", 10, Ct));

    [Theory]
    [InlineData("Latitude", "7420", new[] { "Latitude 7420" })]
    [InlineData("Inspiron", "Inspiron 14 7420 2-in-1", new[] { "Inspiron 14 7420 2-in-1" })]
    [InlineData("XPS Notebook", "XPS 13 9320", new[] { "XPS 13 9320" })]
    [InlineData("XPS Notebook", "9310 2n1", new[] { "XPS Notebook 9310 2n1" })]
    [InlineData("Optiplex", "OptiPlex AIO 7420", new[] { "OptiPlex AIO 7420" })]
    [InlineData("Precision", "3630,Precision 3630 XL Tower", new[] { "Precision 3630", "Precision 3630 XL Tower" })]
    [InlineData("Inspiron", "Inspiron5490", new[] { "Inspiron Inspiron5490" })]
    public void Model_names_put_the_brand_in_front_only_when_missing(string brand, string model, string[] expected) =>
        Assert.Equal(expected, DellCatalog.ModelNames(new DellIndexModel(brand, model, "0000")));

    [Fact]
    public async Task Finds_both_latitude_7420_catalogs_with_or_without_the_vendor_name()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);

        var matches = await catalog.FindModelsAsync("Latitude 7420", 10, Ct);

        Assert.Equal(["0A36", "0A37"], matches.Select(m => m.Key));
        Assert.All(matches, m => Assert.Equal(("dell", "Dell", "Latitude 7420"), (m.CatalogId, m.Vendor, m.Name)));
        Assert.Equal(["0A36", "0A37"], (await catalog.FindModelsAsync("Dell Latitude 7420", 10, Ct)).Select(m => m.Key));
    }

    [Fact]
    public async Task Xps_models_are_found_by_model_number_and_by_brand_words()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);

        var xps9310 = await catalog.FindModelsAsync("xps 9310", 10, Ct);
        var xps9320 = Assert.Single(await catalog.FindModelsAsync("XPS Notebook 9320", 10, Ct));

        Assert.Equal(["0991", "0A43", "0AFC", "09FF"], xps9310.Select(m => m.Key));
        Assert.Equal("XPS Notebook 9310", xps9310[0].Name);
        Assert.Equal("XPS Notebook 9310 2n1", xps9310[3].Name);
        Assert.Equal("XPS 13 9320", xps9320.Name);
    }

    [Fact]
    public async Task Whole_model_numbers_rank_above_numbers_inside_a_word()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);

        var matches = await catalog.FindModelsAsync("inspiron 7420", 10, Ct);

        Assert.Equal(["Inspiron 7420", "Inspiron 14 7420 2-in-1", "Inspiron 14 Plus7420"], matches.Select(m => m.Name));
    }

    [Fact]
    public async Task Comma_separated_model_names_become_aliases()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);

        var match = Assert.Single(await catalog.FindModelsAsync("precision 3630 tower", 10, Ct));

        Assert.Equal("0871", match.Key);
        Assert.Equal("Precision 3630 XL Tower", match.Name);
        Assert.Equal(["Precision 3630"], match.Aliases);
    }

    [Fact]
    public async Task Os_options_follow_what_the_model_catalog_lists()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);

        var options = await catalog.GetOsOptionsAsync(await Xps9310Async(catalog), Ct);

        Assert.Equal([new CatalogOs("windows11", "Windows 11", true, 0), new CatalogOs("windows10", "Windows 10", false, 0)], options);
    }

    [Fact]
    public async Task Windows_10_gets_the_newest_version_of_each_driver_bios_and_firmware()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);
        var model = await Xps9310Async(catalog);
        var status = new List<string>();

        var offers = await catalog.GetDriversAsync(model, new CatalogOs("windows10", "Windows 10", false, 0), new ListProgress(status), Ct);

        Assert.Equal(
            [
                ("Dell XPS 13 9310 System BIOS", "3.37.0"),
                ("Dolby Vision Panel Driver", "1.0.0.1"),
                // 3.0.1584 (September 2021) beats 2.4.1549 (May 2023): the version decides, not the date.
                ("Killer 1650/1675 Wi-Fi Controller Driver", "3.0.1584"),
                ("Micron 2300 PCIe NVMe Solid-State Drive Firmware Update", "2300.0030"),
                ("Realtek USB Audio Driver", "6.3.9600.2250"),
            ],
            offers.Select(o => (o.Title, o.Version)).OrderBy(t => t.Title, StringComparer.Ordinal));
        Assert.DoesNotContain(offers, o => o.Title == "Dell Power Manager Service");
        Assert.Equal(["Downloading the Dell catalog for XPS Notebook 9310"], status);
        Assert.All(offers, o =>
        {
            Assert.Null(o.DeviceInstanceId);
            Assert.Equal(("dell", "Dell official catalog"), (o.SourceId, o.SourceName));
            Assert.Equal(DellCatalogSource.Signer, o.Download!.ExpectedSigner);
            Assert.NotNull(o.Download.Sha256);
            Assert.Equal(InstallMethod.DellUpdatePackage, o.Install.Method);
        });
    }

    [Fact]
    public async Task Bios_offer_carries_the_package_checksum_and_is_flagged_as_firmware()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);
        var model = await Xps9310Async(catalog);

        var offers = await catalog.GetDriversAsync(model, new CatalogOs("windows11", "Windows 11", true, 0), null, Ct);

        var bios = offers.Single(o => o.Category == "BIOS");
        Assert.True(bios.IsFirmware);
        Assert.Equal(new Uri("https://downloads.dell.com/FOLDER14593136M/1/XPS_13_9310_3.37.0.exe"), bios.Download!.Url);
        Assert.Equal("0237b526b794247d2853202ee846bea130b278ee41d737d5f3651fedabc62f9f", bios.Download.Sha256);
        Assert.Equal("Dell Update Package 9G6NJ", bios.Description);
        Assert.True(offers.Single(o => o.Title.StartsWith("Micron", StringComparison.Ordinal)).IsFirmware);
        Assert.False(offers.Single(o => o.Title.StartsWith("Killer", StringComparison.Ordinal)).IsFirmware);
    }

    [Fact]
    public async Task Windows_11_keeps_windows_10_only_packages_and_the_catalog_is_read_once()
    {
        using var dir = new TempDir();
        var (catalog, http) = Create(dir);
        var model = await Xps9310Async(catalog);

        await catalog.GetOsOptionsAsync(model, Ct);
        var offers = await catalog.GetDriversAsync(model, new CatalogOs("windows11", "Windows 11", true, 0), null, Ct);

        Assert.Equal(5, offers.Count);
        Assert.Equal("3.0.1584", offers.Single(o => o.Title.StartsWith("Killer", StringComparison.Ordinal)).Version);
        Assert.Contains(offers, o => o.Title == "Realtek USB Audio Driver");
        Assert.Single(http.Requests, r => r.RequestUri!.AbsoluteUri == Xps9310Url);
        Assert.Single(http.Requests, r => r.RequestUri!.AbsoluteUri == IndexUrl);
    }

    [Fact]
    public async Task Windows_11_prefers_a_version_listed_for_windows_11_and_options_follow_the_os_list()
    {
        using var dir = new TempDir();
        var index = """
            <?xml version="1.0" encoding="utf-16"?>
            <ManifestIndex xmlns="openmanage/cm/dm">
              <GroupManifest>
                <SupportedSystems><Brand><Display lang="en"><![CDATA[Latitude]]></Display>
                  <Model systemID="0ABC"><Display lang="en"><![CDATA[1234]]></Display></Model></Brand></SupportedSystems>
                <ManifestInformation path="FOLDER1/1/Latitude_0ABC.cab" />
              </GroupManifest>
              <GroupManifest>
                <SupportedSystems><Brand><Display lang="en"><![CDATA[Latitude]]></Display>
                  <Model systemID="0DEF"><Display lang="en"><![CDATA[5678]]></Display></Model></Brand></SupportedSystems>
                <ManifestInformation path="FOLDER1/1/Latitude_0DEF.cab" />
              </GroupManifest>
            </ManifestIndex>
            """;
        const string Windows10 = """<OperatingSystem osCode="W10P4" osArch="x64" majorVersion="10"><Display lang="en"><![CDATA[Windows 10 64-Bit]]></Display></OperatingSystem>""";
        const string Windows11 = """<OperatingSystem osCode="W21P4" osArch="x64" majorVersion="10"><Display lang="en"><![CDATA[Windows 11]]></Display></OperatingSystem>""";
        static string Component(string id, string version, string os) => $"""
            <SoftwareComponent releaseID="{id}" vendorVersion="{version}" path="FOLDER2/1/{id}.EXE">
              <Name><Display lang="en"><![CDATA[Touchpad Driver]]></Display></Name>
              <ComponentType value="DRVR" />
              <SupportedOperatingSystems>{os}</SupportedOperatingSystems>
            </SoftwareComponent>
            """;
        var both = $"""<Manifest xmlns="openmanage/cm/dm">{Component("NEW10", "2.0", Windows10)}{Component("OLD11", "1.0", Windows11)}</Manifest>""";
        var windows10Only = $"""<Manifest xmlns="openmanage/cm/dm">{Component("ONLY10", "1.0", Windows10)}</Manifest>""";
        var handler = new FakeHttpHandler()
            .Add(IndexUrl, Utf16(index))
            .Add("https://downloads.dell.com/FOLDER1/1/Latitude_0ABC.cab", both)
            .Add("https://downloads.dell.com/FOLDER1/1/Latitude_0DEF.cab", windows10Only);
        var catalog = new DellModelCatalog(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path);
        var model = Assert.Single(await catalog.FindModelsAsync("Latitude 1234", 10, Ct));
        var options = await catalog.GetOsOptionsAsync(model, Ct);

        var onWindows11 = Assert.Single(await catalog.GetDriversAsync(model, options[0], null, Ct));
        var onWindows10 = Assert.Single(await catalog.GetDriversAsync(model, options[1], null, Ct));

        Assert.Equal(("Dell Update Package OLD11", "1.0"), (onWindows11.Description, onWindows11.Version));
        Assert.Equal(("Dell Update Package NEW10", "2.0"), (onWindows10.Description, onWindows10.Version));
        var older = Assert.Single(await catalog.FindModelsAsync("0DEF", 10, Ct));
        Assert.Equal(["windows10"], (await catalog.GetOsOptionsAsync(older, Ct)).Select(o => o.Id));
    }

    [Fact]
    public async Task Model_catalog_with_a_wrong_hash_is_refused()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler()
            .Add(IndexUrl, File.ReadAllBytes(Fixture.PathOf("search", IndexFixture)))
            .Add(Xps9310Url, File.ReadAllBytes(Fixture.PathOf("search", ModelFixture)));
        var catalog = new DellModelCatalog(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path);

        await Assert.ThrowsAsync<InvalidDataException>(async () => await catalog.GetOsOptionsAsync(await Xps9310Async(catalog), Ct));
    }

    [Fact]
    public async Task Unknown_os_unknown_key_or_another_catalogs_model_is_refused()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);
        var model = await Xps9310Async(catalog);

        await Assert.ThrowsAsync<ArgumentException>(() => catalog.GetDriversAsync(model, new CatalogOs("11.0.24H2", "Windows 11", true, 26100), null, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => catalog.GetOsOptionsAsync(model with { Key = "FFFF" }, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => catalog.GetOsOptionsAsync(model with { CatalogId = "hp" }, Ct));
    }

    private sealed class ListProgress(List<string> lines) : IProgress<string>
    {
        public void Report(string value) => lines.Add(value);
    }
}
