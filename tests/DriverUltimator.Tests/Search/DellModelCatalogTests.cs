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

    // Four Intel Bluetooth packages of the XPS 13 9310 catalog, all Dell component 103306, under four names.
    private const string RenamedFixture = "dell-xps-0a43-bluetooth-renamed.utf16.xml";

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

    private static (DellModelCatalog Catalog, FakeHttpHandler Http) Create(TempDir dir, string modelFixture = ModelFixture)
    {
        var model = File.ReadAllBytes(Fixture.PathOf("search", modelFixture));
        var handler = new FakeHttpHandler()
            .Add(IndexUrl, IndexFor(model))
            .Add(Xps9310Url, model);
        return (new DellModelCatalog(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path), handler);
    }

    private static string ReleaseIdOf(DriverOffer offer) =>
        (offer.Description ?? string.Empty).Replace("Dell Update Package ", string.Empty, StringComparison.Ordinal);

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
    public async Task A_renamed_package_is_left_out_when_newer_packages_list_all_of_its_devices()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir, RenamedFixture);
        var model = await Xps9310Async(catalog);

        var onWindows11 = await catalog.GetDriversAsync(model, new CatalogOs("windows11", "Windows 11", true, 0), null, Ct);
        var onWindows10 = await catalog.GetDriversAsync(model, new CatalogOs("windows10", "Windows 10", false, 0), null, Ct);

        // 989C2 (22.0.0.2, October 2020) lists nothing that 24.40.0.3 and 22.200.0.2 do not list between them.
        // 22.200.0.2 stays because it is the newest package for the Intel 8265 (USB\VID_8087&PID_0A2B), which
        // 24.40.0.3 dropped; 21.110.0.3 predates DCH drivers and lists PCI IDs no newer package lists.
        Assert.Equal(
            [
                ("V7DPV", "24.40.0.3", "Intel BE2xx/AX4xx/AX2xx/9xxx and Killer BE17xx/AX16xx Bluetooth Driver"),
                ("XJFW3", "22.200.0.2", "Killer AX1690/AX1675/AX1650 and Intel AX411/AX211/AX210/AX201/AX200/9560/9462/9260/8265/8260/7265/3165 Bluetooth UWD Driver"),
                ("562FN", "21.110.0.3", "Killer AX1650 and Intel AX200/AX201/9260/9560/9462/8265/8260/7265/3165 Bluetooth UWD Driver"),
            ],
            onWindows11.Select(o => (ReleaseIdOf(o), o.Version, o.Title)).OrderByDescending(t => t.Version, StringComparer.Ordinal));

        // 24.40.0.3 is for Windows 11 only, so on Windows 10 22.200.0.2 alone replaces 22.0.0.2.
        Assert.Equal(["Dell Update Package 562FN", "Dell Update Package XJFW3"], onWindows10.Select(o => o.Description).Order(StringComparer.Ordinal));
    }

    [Theory]
    // Windows matches USB\VID_8087&PID_0026 to a device whose hardware IDs include ...&REV_0001.
    [InlineData(
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026&amp;REV_0001</Generic></Device>""",
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device>""",
        true)]
    // ...but not the other way round: the older package also serves other revisions.
    [InlineData(
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device>""",
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026&amp;REV_0001</Generic></Device>""",
        false)]
    // A PCI ID without a subsystem serves every subsystem.
    [InlineData(
        """<Device componentID="1" infType="base"><PCIInfo vendorID="8086" deviceID="2723" subVendorID="8086" subDeviceID="0080" /></Device>""",
        """<Device componentID="1" infType="base"><PCIInfo vendorID="8086" deviceID="2723" subVendorID="" subDeviceID="" /></Device>""",
        true)]
    // The same hardware under another Dell component is a different product line.
    [InlineData(
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device>""",
        """<Device componentID="2" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device>""",
        false)]
    // An extension INF is an add-on to the base driver, so the newer package must carry the same extension.
    [InlineData(
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device><Device componentID="1" infType="extension" id="{5AFF9434-8CF0-4FBA-AA68-6669000CB34A}" />""",
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device>""",
        false)]
    [InlineData(
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device><Device componentID="1" infType="extension" id="{5AFF9434-8CF0-4FBA-AA68-6669000CB34A}" />""",
        """<Device componentID="1" infType="extension" id="{5aff9434-8cf0-4fba-aa68-6669000cb34a}" /><Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026&amp;REV_0001</Generic><Generic>USB\VID_8087&amp;PID_0026</Generic></Device>""",
        true)]
    // A device Dell names only by its display name could be anything, so the package is kept.
    [InlineData(
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device><Device componentID="1" infType="base" />""",
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device>""",
        false)]
    // Every component of the older package must live on in a newer one.
    [InlineData(
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device><Device componentID="2" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device>""",
        """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device>""",
        false)]
    public async Task A_package_is_left_out_only_when_newer_packages_list_all_of_its_devices(string olderDevices, string newerDevices, bool leftOut)
    {
        using var dir = new TempDir();
        var offers = await RenamedPairAsync(dir, olderDevices, newerDevices, false, false);

        Assert.Equal(leftOut ? ["NEW"] : ["NEW", "OLD"], offers.Select(o => ReleaseIdOf(o)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task On_windows_11_a_windows_10_package_does_not_replace_one_listed_for_windows_11()
    {
        using var dir = new TempDir();
        const string Devices = """<Device componentID="1" infType="base"><Generic>USB\VID_8087&amp;PID_0026</Generic></Device>""";

        var newerForWindows10Only = await RenamedPairAsync(dir, Devices, Devices, olderOnWindows11: true, newerOnWindows11: false);
        var bothForWindows11 = await RenamedPairAsync(dir, Devices, Devices, olderOnWindows11: true, newerOnWindows11: true);

        Assert.Equal(2, newerForWindows10Only.Count);
        Assert.Equal("Dell Update Package NEW", Assert.Single(bothForWindows11).Description);
    }

    /// <summary>
    /// A catalog with an older package and a newer one under another name, as Dell lists a renamed
    /// package, and the offers for Windows 11 (when either is listed for it) or else Windows 10.
    /// </summary>
    private static async Task<IReadOnlyList<DriverOffer>> RenamedPairAsync(
        TempDir dir, string olderDevices, string newerDevices, bool olderOnWindows11, bool newerOnWindows11)
    {
        var index = """
            <?xml version="1.0" encoding="utf-16"?>
            <ManifestIndex xmlns="openmanage/cm/dm">
              <GroupManifest>
                <SupportedSystems><Brand><Display lang="en"><![CDATA[Latitude]]></Display>
                  <Model systemID="0ABC"><Display lang="en"><![CDATA[1234]]></Display></Model></Brand></SupportedSystems>
                <ManifestInformation path="FOLDER1/1/Latitude_0ABC.cab" />
              </GroupManifest>
            </ManifestIndex>
            """;
        const string Windows10 = """<OperatingSystem osCode="W10P4" osArch="x64" majorVersion="10"><Display lang="en"><![CDATA[Windows 10 64-Bit]]></Display></OperatingSystem>""";
        const string Windows11 = """<OperatingSystem osCode="W21P4" osArch="x64" majorVersion="10"><Display lang="en"><![CDATA[Windows 11]]></Display></OperatingSystem>""";
        static string Component(string id, string name, string version, string devices, bool windows11) => $"""
            <SoftwareComponent releaseID="{id}" vendorVersion="{version}" path="FOLDER2/1/{id}.EXE">
              <Name><Display lang="en"><![CDATA[{name}]]></Display></Name>
              <ComponentType value="DRVR" />
              <SupportedDCHDevices>{devices}</SupportedDCHDevices>
              <SupportedOperatingSystems>{(windows11 ? Windows11 : Windows10)}</SupportedOperatingSystems>
            </SoftwareComponent>
            """;
        var model = $"""
            <Manifest xmlns="openmanage/cm/dm">
            {Component("OLD", "Intel AX200/AX201 Bluetooth UWD Driver", "22.0.0.2", olderDevices, olderOnWindows11)}
            {Component("NEW", "Intel AX2xx Bluetooth Driver", "24.40.0.3", newerDevices, newerOnWindows11)}
            </Manifest>
            """;
        var handler = new FakeHttpHandler()
            .Add(IndexUrl, Utf16(index))
            .Add("https://downloads.dell.com/FOLDER1/1/Latitude_0ABC.cab", model);
        var catalog = new DellModelCatalog(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, Path.Combine(dir.Path, Guid.NewGuid().ToString("N")));
        var match = Assert.Single(await catalog.FindModelsAsync("0ABC", 10, Ct));
        var windows11 = olderOnWindows11 || newerOnWindows11;
        return await catalog.GetDriversAsync(match, windows11 ? new CatalogOs("windows11", "Windows 11", true, 0) : new CatalogOs("windows10", "Windows 10", false, 0), null, Ct);
    }

    [Fact]
    public async Task Only_the_last_eight_model_catalogs_stay_loaded_and_none_for_longer_than_a_day()
    {
        using var dir = new TempDir();
        var systemIds = Enumerable.Range(1, 9).Select(i => $"0A0{i}").ToList();
        var groups = string.Concat(systemIds.Select(id => $"""
            <GroupManifest>
              <SupportedSystems><Brand><Display lang="en"><![CDATA[Latitude]]></Display>
                <Model systemID="{id}"><Display lang="en"><![CDATA[M{id}]]></Display></Model></Brand></SupportedSystems>
              <ManifestInformation path="FOLDER1/1/Latitude_{id}.cab" />
            </GroupManifest>
            """));
        var handler = new FakeHttpHandler().Add(IndexUrl, Utf16($"""<ManifestIndex xmlns="openmanage/cm/dm">{groups}</ManifestIndex>"""));
        foreach (var id in systemIds)
        {
            handler.Add($"https://downloads.dell.com/FOLDER1/1/Latitude_{id}.cab", $"""
                <Manifest xmlns="openmanage/cm/dm">
                  <SoftwareComponent releaseID="R{id}" vendorVersion="1.0" path="FOLDER2/1/R{id}.EXE">
                    <Name><Display lang="en"><![CDATA[Touchpad Driver]]></Display></Name>
                    <ComponentType value="DRVR" />
                  </SoftwareComponent>
                </Manifest>
                """);
        }

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
        var log = new ListLog();
        var catalog = new DellModelCatalog(new HttpClient(handler), new FakeProcessRunner(), log, dir.Path, clock);
        async Task OpenAsync(string systemId) =>
            await catalog.GetOsOptionsAsync(Assert.Single(await catalog.FindModelsAsync(systemId, 10, Ct)), Ct);
        int Loads(string systemId) => log.Lines.Count(l => l.Contains($"Latitude_{systemId}.cab", StringComparison.Ordinal));

        foreach (var id in systemIds)
        {
            await OpenAsync(id);
        }

        await OpenAsync("0A09");
        await OpenAsync("0A02");
        await OpenAsync("0A01");

        // The ninth model pushed out the first, which is read again; the others were still loaded.
        Assert.Equal([2, 1, 1, 1, 1, 1, 1, 1, 1], systemIds.Select(Loads));

        clock.Now += TimeSpan.FromHours(25);
        await OpenAsync("0A09");

        Assert.Equal(2, Loads("0A09"));
        Assert.Equal(2, log.Lines.Count(l => l.Contains("the catalog index names", StringComparison.Ordinal)));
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

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ListProgress(List<string> lines) : IProgress<string>
    {
        public void Report(string value) => lines.Add(value);
    }
}
