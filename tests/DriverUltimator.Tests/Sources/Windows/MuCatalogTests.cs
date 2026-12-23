using System.Net;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;

namespace DriverUltimator.Tests.Sources.Windows;

public class MuCatalogSearchParserTests
{
    [Fact]
    public void Parses_every_row_of_a_real_search_page()
    {
        var rows = MuCatalogSearchParser.Parse(Fixture.Read("windows", "mucatalog-search-5917.html"));

        Assert.Equal(25, rows.Count);
        var first = rows.Single(r => r.UpdateId == "aa2468d7-a783-4fd3-96b0-48475d794dbd");
        Assert.Equal("Intel Corporation Display Driver Update (31.0.101.2145)", first.Title);
        Assert.Equal("Windows 10, version 1903 and later, Servicing Drivers", first.Products);
        Assert.Equal("Drivers (Video)", first.Classification);
        Assert.Equal(new DateOnly(2026, 9, 1), first.LastUpdated);
        Assert.Equal("31.0.101.2145", first.Version);
        Assert.Equal(338185221, first.SizeBytes);
    }

    [Fact]
    public void Version_falls_back_to_the_title_when_the_column_says_na()
    {
        var rows = MuCatalogSearchParser.Parse(Fixture.Read("windows", "mucatalog-search-5917-subsys.html"));
        Assert.All(rows, r => Assert.NotNull(r.Version));
        Assert.Contains(rows, r => r.Title == "Intel Corporation - Display - 31.0.101.2121" && r.Version == "31.0.101.2121");
    }

    [Fact]
    public void Entities_are_decoded_and_spaces_collapsed()
    {
        var rows = MuCatalogSearchParser.Parse(Fixture.Read("windows", "mucatalog-search-10ec-8168.html"));
        Assert.Contains(rows, r => r.Products.Contains("Upgrade & Servicing Drivers", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, r => r.Products.Contains("  ", StringComparison.Ordinal) || r.Products.Contains("&amp;", StringComparison.Ordinal));
    }

    [Fact]
    public void The_catalog_error_page_is_recognised_and_is_not_an_empty_result()
    {
        var html = Fixture.Read("windows", "mucatalog-search-error.html");

        Assert.Equal("8DDD0010", MuCatalogSearchParser.ErrorNumber(html));
        Assert.Empty(MuCatalogSearchParser.Parse(html));
        Assert.Null(MuCatalogSearchParser.ErrorNumber(Fixture.Read("windows", "mucatalog-search-5917.html")));
    }

    [Fact]
    public void Reads_the_page_count()
    {
        Assert.Equal(40, MuCatalogSearchParser.PageCount(Fixture.Read("search", "mucatalog-search-24fd-page1-excerpt.html")));
        Assert.Equal(1, MuCatalogSearchParser.PageCount("<html></html>"));
    }

    [Theory]
    [InlineData("Intel Corporation - Display - 31.0.101.2121", "31.0.101.2121")]
    [InlineData("Realtek Driver Update (10.79.50.1003)", "10.79.50.1003")]
    [InlineData("Intel - net - 22.200.0.6", "22.200.0.6")]
    [InlineData("No version here", null)]
    public void Reads_versions_from_titles(string title, string? expected) =>
        Assert.Equal(expected, MuCatalogSearchParser.VersionFromTitle(title));
}

public class MuCatalogOsRuleTests
{
    private const int Win10_22H2 = 19045;
    private const int Win11_23H2 = 22631;

    [Theory]
    [InlineData("Windows 10, version 1903 and later, Servicing Drivers", true)]
    [InlineData("Windows 10, Vibranium and later, Servicing Drivers, Windows 10, Vibranium and later, Upgrade & Servicing Drivers", true)]
    [InlineData("Windows 10 version 1803 and Later Servicing Drivers, Windows 10 Version 1803 and Later Upgrade & Servicing Drivers", true)]
    [InlineData("Windows 10 Fall Creators Update and Later Servicing Drivers", true)]
    [InlineData("Windows 10 and later drivers", true)]
    [InlineData("Windows - Client, version 21H2 and later, Servicing Drivers", false)]
    [InlineData("Windows 11 Client, version 22H2 and later, Servicing Drivers", false)]
    [InlineData("Windows 11 Client, version 24H2 and later, Servicing Drivers, Windows 11 Client S, version 24H2 and later, Servicing Drivers", false)]
    [InlineData("Windows 10 S, version 1809 and later, Servicing Drivers", false)]
    [InlineData("Windows - Server, version 21H2 and later, Servicing Drivers", false)]
    public void Windows_10_22H2(string products, bool expected) =>
        Assert.Equal(expected, MuCatalogOsRule.AppliesTo(products, Win10_22H2));

    [Fact]
    public void A_windows_10_release_newer_than_this_build_is_refused() =>
        Assert.False(MuCatalogOsRule.AppliesTo("Windows 10, Vibranium and later, Servicing Drivers", 18363));

    [Theory]
    [InlineData("Windows 11 Client, version 22H2 and later, Servicing Drivers", true)]
    [InlineData("Windows - Client, version 21H2 and later, Servicing Drivers", true)]
    [InlineData("Windows 11 Client, version 24H2 and later, Servicing Drivers", false)]
    [InlineData("Windows 10, version 1903 and later, Servicing Drivers", true)]
    public void Windows_11_23H2(string products, bool expected) =>
        Assert.Equal(expected, MuCatalogOsRule.AppliesTo(products, Win11_23H2));

    [Fact]
    public void Realtek_windows_11_only_rows_are_not_offered_on_windows_10()
    {
        var rows = MuCatalogSearchParser.Parse(Fixture.Read("windows", "mucatalog-search-10ec-8168.html"));
        var win11Only = rows.Where(r => r.Version == "10.74.1128.2024").ToList();
        Assert.NotEmpty(win11Only);
        Assert.All(win11Only, r => Assert.False(MuCatalogOsRule.AppliesTo(r.Products, Win10_22H2)));
        Assert.Contains(rows, r => r.Version == "10.79.50.1003" && MuCatalogOsRule.AppliesTo(r.Products, Win10_22H2));
    }
}

public class MuCatalogSelectionTests
{
    [Fact]
    public void Queries_go_from_subsys_to_chip()
    {
        Assert.Equal(
            [@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C", @"PCI\VEN_8086&DEV_5917"],
            MuCatalogSelection.QueriesFor(TestSystems.Uhd620));
        Assert.Equal(
            [@"USB\VID_8087&PID_0A2B"],
            MuCatalogSelection.QueriesFor(TestSystems.Device("bt", @"USB\VID_8087&PID_0A2B&REV_0010", @"USB\VID_8087&PID_0A2B")));
        Assert.Equal(
            [@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0236&SUBSYS_103C83B2", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0236"],
            MuCatalogSelection.QueriesFor(TestSystems.Device("a", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0236&SUBSYS_103C83B2&REV_1000")));
        Assert.Equal([@"ACPI\INT3400"], MuCatalogSelection.QueriesFor(TestSystems.Device("a", @"ACPI\INT3400", @"*INT3400")));
    }

    [Fact]
    public void Acpi_ids_are_searched_in_the_short_form_the_catalog_knows()
    {
        // Windows 10 lists the long form first; the catalog finds nothing for it.
        Assert.Equal(
            [@"ACPI\INT33A0"],
            MuCatalogSelection.QueriesFor(TestSystems.Device("a", @"ACPI\VEN_INT&DEV_33A0", @"ACPI\INT33A0", "*INT33A0")));
        Assert.Equal(
            [@"ACPI\80860F14"],
            MuCatalogSelection.QueriesFor(TestSystems.Device("a", @"ACPI\VEN_8086&DEV_0F14", @"ACPI\80860F14", "*80860F14")));
        Assert.Null(MuCatalogSelection.CatalogAcpiId(@"PCI\VEN_8086&DEV_24FD"));
    }

    [Theory]
    [InlineData(@"BTHLE\DEV_A4C3F0123456")]
    [InlineData(@"BTHENUM\DEV_A4C3F0123456")]
    [InlineData(@"BTHLEDEVICE\{00001800-0000-1000-8000-00805F9B34FB}_DEV_A4C3F0123456")]
    [InlineData(@"BTHENUM\{0000110B-0000-1000-8000-00805F9B34FB}_LOCALMFG&000F_A4C3F0123456")]
    [InlineData(@"SWD\RADIO\A4:C3:F0:12:34:56")]
    [InlineData(@"1394\0800460300A1B2C3")]
    public void Ids_with_a_device_address_are_recognised(string id) => Assert.True(MuCatalogSelection.HasDeviceAddress(id));

    [Theory]
    [InlineData(@"BTHENUM\{0000110B-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&2004")]
    [InlineData(@"BTHENUM\{0000110B-0000-1000-8000-00805F9B34FB}_LOCALMFG&000F")]
    [InlineData(@"BTHLE\DEV_VID&02045E_PID&0B13_REV&0509")]
    [InlineData(@"BTHLEDEVICE\{00001812-0000-1000-8000-00805F9B34FB}_DEV_VID&02045E_PID&0B13_REV&0509")]
    [InlineData(@"BTH\MS_BTHLE")]
    [InlineData(@"PCI\VEN_8086&DEV_24FD&SUBSYS_10108086&REV_78")]
    [InlineData(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0236&SUBSYS_103C83B2&REV_1000")]
    [InlineData(@"USB\VID_04F2&PID_B5EE&REV_9237&MI_00")]
    [InlineData(@"ACPI\VEN_INT&DEV_33A0")]
    public void Ordinary_ids_have_no_device_address(string id) => Assert.False(MuCatalogSelection.HasDeviceAddress(id));

    [Fact]
    public void Ids_with_a_device_address_are_never_searched()
    {
        var headset = TestSystems.Device(
            "headset",
            @"BTHENUM\DEV_A4C3F0123456",
            @"BTHENUM\{0000111E-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&2004") with { DeviceClass = "Bluetooth" };
        var mouse = TestSystems.Device("mouse", @"BTHLE\DEV_A4C3F0123456") with { DeviceClass = "Bluetooth" };

        Assert.Equal([@"BTHENUM\{0000111E-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&2004"], MuCatalogSelection.QueriesFor(headset));
        Assert.Empty(MuCatalogSelection.QueriesFor(mouse));
        var queries = MicrosoftUpdateCatalogSource.PlanQueries([headset, mouse]).SelectMany(p => p.Queries).ToList();
        Assert.DoesNotContain(queries, q => q.Contains("A4C3F0123456", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Only_devices_that_need_a_driver_or_matter_are_searched()
    {
        Assert.True(MuCatalogSelection.ShouldQuery(TestSystems.Uhd620));
        Assert.True(MuCatalogSelection.ShouldQuery(TestSystems.Device("x", @"ACPI\X") with { State = DeviceState.MissingDriver }));
        Assert.True(MuCatalogSelection.ShouldQuery(TestSystems.Device("x", @"PCI\VEN_8086&DEV_24FD") with { DeviceClass = "Net" }));
        Assert.False(MuCatalogSelection.ShouldQuery(TestSystems.Device("x", @"PCI\VEN_8086&DEV_9D21") with { DeviceClass = "System" }));
    }

    [Fact]
    public void Ranking_puts_the_newest_windows_10_row_first()
    {
        var rows = MuCatalogSearchParser.Parse(Fixture.Read("windows", "mucatalog-search-5917-subsys.html"))
            .Concat(MuCatalogSearchParser.Parse(Fixture.Read("windows", "mucatalog-search-5917.html")));

        var ranked = MuCatalogSelection.Rank(rows, TestSystems.Uhd620, 19045, "x64");

        // Before the hardware ID check: 2145 is newest, but it turns out to be a Dell-only build.
        Assert.Equal("31.0.101.2145", ranked[0].Version);
        Assert.All(ranked, r => Assert.True(MuCatalogOsRule.AppliesTo(r.Products, 19045)));
        Assert.Contains(ranked, r => r.Version == "31.0.101.2121");
    }

    [Fact]
    public void A_working_device_without_a_version_is_not_searched_unless_its_class_matters() =>
        Assert.False(MuCatalogSelection.ShouldQuery(TestSystems.Device("x", @"ACPI\INT3400") with { DriverVersion = null, DeviceClass = "System" }));

    [Theory]
    [InlineData(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C&REV_07", @"PCI\VEN_8086&DEV_5917")]
    [InlineData(@"USB\VID_04F2&PID_B67C&REV_0010&MI_00", @"USB\VID_04F2&PID_B67C&MI_00")]
    [InlineData(@"HDAUDIO\FUNC_01&VEN_14F1&DEV_2008&SUBSYS_103C83B2&REV_1001", @"HDAUDIO\FUNC_01&VEN_14F1&DEV_2008")]
    public void Chip_ids_drop_revision_and_subsystem(string id, string expected) =>
        Assert.Equal(expected, MuCatalogSelection.ChipId(id));

    [Fact]
    public void Manufacturer_rows_are_preferred()
    {
        MuCatalogRow Row(string title, string version) => new(Guid.NewGuid().ToString(), title, "Windows 10, version 1903 and later, Servicing Drivers", "Drivers (Networking)", null, version, null);
        var nic = TestSystems.Device("nic", @"PCI\VEN_10EC&DEV_8168") with { Manufacturer = "Realtek" };

        var row = MuCatalogSelection.Choose([Row("Other Vendor - net - 99.0", "99.0"), Row("Realtek - net - 10.1", "10.1")], nic, 19045, "x64");

        Assert.Equal("10.1", row!.Version);
    }

    [Fact]
    public void Generic_display_driver_falls_back_to_the_vendor_id_for_the_maker() =>
        Assert.Equal("Intel", MuCatalogSelection.ManufacturerWord(TestSystems.Uhd620));

    [Theory]
    [InlineData("Drivers (Video)", "Graphics")]
    [InlineData("Drivers (Networking)", "Network")]
    [InlineData("Drivers (Other Hardware)", "Other Hardware")]
    public void Classification_becomes_a_category(string classification, string expected) =>
        Assert.Equal(expected, MuCatalogSelection.Category(classification));
}

public class MuCatalogDetailsParserTests
{
    [Fact]
    public void Reads_the_supported_hardware_ids()
    {
        var ids = MuCatalogDetailsParser.SupportedHardwareIds(Fixture.Read("windows", "mucatalog-details-0b6e69ff.html"));

        Assert.Contains(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C", ids);
        Assert.All(ids, id => Assert.StartsWith(@"PCI\VEN_8086&DEV_", id, StringComparison.Ordinal));
    }

    [Fact]
    public void The_31_0_101_2145_build_is_for_dell_boards_only_and_does_not_fit_this_hp()
    {
        var ids = MuCatalogDetailsParser.SupportedHardwareIds(Fixture.Read("windows", "mucatalog-details-aa2468d7.html"));

        Assert.Contains(@"PCI\VEN_8086&DEV_5917&SUBSYS_087A1028", ids);
        Assert.False(MuCatalogDetailsParser.SupportsDevice(ids, TestSystems.Uhd620));
    }

    [Fact]
    public void Hp_build_fits_this_pc()
    {
        var ids = MuCatalogDetailsParser.SupportedHardwareIds(Fixture.Read("windows", "mucatalog-details-0b6e69ff.html"));
        Assert.True(MuCatalogDetailsParser.SupportsDevice(ids, TestSystems.Uhd620));
    }

    [Fact]
    public void A_generic_chip_id_fits_any_board() =>
        Assert.True(MuCatalogDetailsParser.SupportsDevice([@"PCI\VEN_8086&DEV_5917"], TestSystems.Uhd620));

    [Fact]
    public void Page_without_the_list_gives_nothing() =>
        Assert.Empty(MuCatalogDetailsParser.SupportedHardwareIds("<html></html>"));

    [Fact]
    public void Reads_the_architecture()
    {
        // One title and version, two builds: the catalog's results do not tell them apart.
        Assert.Equal("AMD64", MuCatalogDetailsParser.Architecture(Fixture.Read("windows", "mucatalog-details-4381ef7a.html")));
        Assert.Equal("X86", MuCatalogDetailsParser.Architecture(Fixture.Read("windows", "mucatalog-details-7bd9aaca.html")));
        Assert.Null(MuCatalogDetailsParser.Architecture(Fixture.Read("windows", "mucatalog-details-0b6e69ff.html")));
    }

    [Theory]
    [InlineData("AMD64", "x64", true)]
    [InlineData("X86", "x64", false)]
    [InlineData("ARM64", "x64", false)]
    [InlineData("ARM64", "arm64", true)]
    [InlineData("AMD64", "arm64", false)]
    [InlineData("X86", "x86", true)]
    [InlineData("AMD64, X86", "x64", true)]
    [InlineData(null, "x64", true)]
    public void Architecture_must_match_the_pc(string? architecture, string system, bool expected) =>
        Assert.Equal(expected, MuCatalogDetailsParser.FitsArchitecture(architecture, system));
}

public class MuCatalogDownloadDialogTests
{
    [Fact]
    public void Reads_url_and_converts_base64_digests_to_hex()
    {
        var download = MuCatalogDownloadDialog.Parse(Fixture.Read("windows", "mucatalog-downloaddialog.html"));

        Assert.NotNull(download);
        Assert.Equal(
            new Uri("https://catalog.s.download.windowsupdate.com/c/msdownload/update/driver/drvs/2026/12/2b5ca6f1-89f4-4202-a9b6-c40f474d1025_c2b01130e08b9080181296a7b0d49c9c63327a4f.cab"),
            download.Url);
        Assert.Equal("2b5ca6f1-89f4-4202-a9b6-c40f474d1025_c2b01130e08b9080181296a7b0d49c9c63327a4f.cab", download.FileName);

        // The catalog names files <guid>_<sha1>.cab, so the converted digest must equal that suffix.
        Assert.Equal("c2b01130e08b9080181296a7b0d49c9c63327a4f", download.Sha1, ignoreCase: true);
        Assert.Equal(64, download.Sha256!.Length);
    }

    [Fact]
    public void Page_without_files_gives_null() => Assert.Null(MuCatalogDownloadDialog.Parse("<html></html>"));

    [Fact]
    public void Server_file_names_cannot_contain_path_separators()
    {
        var html = Fixture.Read("windows", "mucatalog-downloaddialog.html")
            .Replace("fileName = '2b5ca6f1", @"fileName = '..\..\evil/2b5ca6f1", StringComparison.Ordinal);
        var name = MuCatalogDownloadDialog.Parse(html)!.FileName;
        Assert.DoesNotContain('\\', name);
        Assert.DoesNotContain('/', name);
    }

    [Fact]
    public void Form_body_matches_the_catalog_page() =>
        Assert.Equal(
            """[{"size":0,"languages":"","uidInfo":"abc","updateID":"abc"}]""",
            MuCatalogDownloadDialog.UpdateIdsJson("abc"));
}

public class MicrosoftUpdateCatalogSourceTests
{
    private const string HpBuild2121 = "0b6e69ff-53ac-4538-9652-7408ce703945";
    private const string DellBuild2145 = "aa2468d7-a783-4fd3-96b0-48475d794dbd";

    [Fact]
    public async Task End_to_end_skips_other_makers_builds_and_offers_the_hp_one()
    {
        // Details pages not served here answer 404 and count as "does not fit".
        var handler = new FakeHttpHandler()
            .Add(MicrosoftUpdateCatalogSource.SearchUrl(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C").AbsoluteUri, Fixture.Read("windows", "mucatalog-search-5917-subsys.html"), mediaType: "text/html")
            .Add(MicrosoftUpdateCatalogSource.SearchUrl(@"PCI\VEN_8086&DEV_5917").AbsoluteUri, Fixture.Read("windows", "mucatalog-search-5917.html"), mediaType: "text/html")
            .Add(MicrosoftUpdateCatalogSource.DetailsUrl(DellBuild2145).AbsoluteUri, Fixture.Read("windows", "mucatalog-details-aa2468d7.html"), mediaType: "text/html")
            .Add(MicrosoftUpdateCatalogSource.DetailsUrl(HpBuild2121).AbsoluteUri, Fixture.Read("windows", "mucatalog-details-0b6e69ff.html"), mediaType: "text/html")
            .Add("https://catalog.update.microsoft.com/DownloadDialog.aspx", Fixture.Read("windows", "mucatalog-downloaddialog.html"), mediaType: "text/html");
        var source = new MicrosoftUpdateCatalogSource(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, Path.GetTempPath());

        var offers = await source.FindOffersAsync(TestSystems.HpEliteBook840G5, [TestSystems.Uhd620], null, TestContext.Current.CancellationToken);

        var offer = Assert.Single(offers);
        Assert.Equal("31.0.101.2121", offer.Version);
        Assert.Equal(new DateOnly(2023, 3, 2), offer.ReleaseDate);
        Assert.Equal(TestSystems.Uhd620.InstanceId, offer.DeviceInstanceId);
        Assert.Equal("Graphics", offer.Category);
        Assert.Equal(InstallMethod.InfCab, offer.Install.Method);
        Assert.Equal("Microsoft", offer.Download!.ExpectedSigner);
        Assert.Equal(MicrosoftUpdateCatalogSource.DetailsUrl(HpBuild2121), offer.DetailsUrl);

        Assert.Contains(handler.Requests, r => r.RequestUri == MicrosoftUpdateCatalogSource.DetailsUrl(DellBuild2145));
        var post = handler.Requests.Single(r => r.Method == HttpMethod.Post);
        Assert.Equal("application/x-www-form-urlencoded", post.Content!.Headers.ContentType!.MediaType);
        var body = WebUtility.UrlDecode(handler.Bodies[handler.Requests.IndexOf(post)]);
        Assert.Equal($$"""updateIDs=[{"size":0,"languages":"","uidInfo":"{{HpBuild2121}}","updateID":"{{HpBuild2121}}"}]""", body);
    }

    [Fact]
    public async Task An_x86_build_with_the_same_title_and_ids_is_skipped_on_x64()
    {
        // Live rows for HDAUDIO\FUNC_01&VEN_14F1&DEV_2008: 8.65.320.20 comes as X86 (6f825e20, listed first)
        // and AMD64 (28cec138), both listing SUBSYS_103C836E. The board search is not served (404).
        const string X86Build = "6f825e20-f272-48a4-b2be-cc945cdb7d51";
        const string Amd64Build = "28cec138-53c6-46bc-9f1a-ee8fce29e6d9";
        var handler = new FakeHttpHandler()
            .Add(MicrosoftUpdateCatalogSource.SearchUrl(@"HDAUDIO\FUNC_01&VEN_14F1&DEV_2008").AbsoluteUri, Fixture.Read("windows", "mucatalog-search-14f1-2008-excerpt.html"), mediaType: "text/html")
            .Add("https://catalog.update.microsoft.com/DownloadDialog.aspx", Fixture.Read("windows", "mucatalog-downloaddialog.html"), mediaType: "text/html");
        foreach (var id in new[] { "4381ef7a-bcbb-44f3-b388-cfd200e64643", "7bd9aaca-352a-4fdc-a8f7-3ae4e483b1ed", X86Build, Amd64Build })
        {
            handler.Add(MicrosoftUpdateCatalogSource.DetailsUrl(id).AbsoluteUri, Fixture.Read("windows", $"mucatalog-details-{id[..8]}.html"), mediaType: "text/html");
        }

        var audio = TestSystems.Device(
            @"HDAUDIO\FUNC_01&VEN_14F1&DEV_2008&SUBSYS_103C836E&REV_1001\4&1",
            @"HDAUDIO\FUNC_01&VEN_14F1&DEV_2008&SUBSYS_103C836E&REV_1001",
            @"HDAUDIO\FUNC_01&VEN_14F1&DEV_2008&SUBSYS_103C836E") with { DeviceClass = "MEDIA", Manufacturer = "Conexant" };
        var source = new MicrosoftUpdateCatalogSource(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, Path.GetTempPath());

        var offer = Assert.Single(await source.FindOffersAsync(TestSystems.HpEliteBook840G5, [audio], null, TestContext.Current.CancellationToken));

        Assert.Equal("8.65.320.20", offer.Version);
        Assert.Equal(MicrosoftUpdateCatalogSource.DetailsUrl(Amd64Build), offer.DetailsUrl);
        Assert.Contains(handler.Requests, r => r.RequestUri == MicrosoftUpdateCatalogSource.DetailsUrl(X86Build));
    }

    [Fact]
    public async Task The_catalog_error_page_counts_as_a_failed_search()
    {
        var error = Fixture.Read("windows", "mucatalog-search-error.html");
        var handler = new FakeHttpHandler()
            .Add(MicrosoftUpdateCatalogSource.SearchUrl(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C").AbsoluteUri, error, mediaType: "text/html")
            .Add(MicrosoftUpdateCatalogSource.SearchUrl(@"PCI\VEN_8086&DEV_5917").AbsoluteUri, error, mediaType: "text/html");
        var log = new ListLog();
        var source = new MicrosoftUpdateCatalogSource(new HttpClient(handler), new FakeProcessRunner(), log, Path.GetTempPath());

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            source.FindOffersAsync(TestSystems.HpEliteBook840G5, [TestSystems.Uhd620], null, TestContext.Current.CancellationToken));
        Assert.Contains(log.Lines, l => l.StartsWith("WARN", StringComparison.Ordinal) && l.Contains("8DDD0010", StringComparison.Ordinal));
    }

    [Fact]
    public void Later_result_pages_have_their_own_address() =>
        Assert.Equal(
            "https://catalog.update.microsoft.com/Search.aspx?q=PCI%5CVEN_8086%26DEV_24FD&p=2",
            MicrosoftUpdateCatalogSource.SearchUrl(@"PCI\VEN_8086&DEV_24FD", 2).AbsoluteUri);

    [Fact]
    public async Task Unreachable_catalog_is_reported_as_an_error()
    {
        var source = new MicrosoftUpdateCatalogSource(new HttpClient(new FakeHttpHandler()), new FakeProcessRunner(), NullAppLog.Instance, Path.GetTempPath());
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            source.FindOffersAsync(TestSystems.HpEliteBook840G5, [TestSystems.Uhd620], null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Query_budget_is_capped()
    {
        var devices = Enumerable.Range(0, 100)
            .Select(i => TestSystems.Device($"d{i}", $@"PCI\VEN_8086&DEV_{i:X4}&SUBSYS_00001234") with { State = DeviceState.MissingDriver })
            .ToList();

        var plan = MicrosoftUpdateCatalogSource.PlanQueries(devices);

        Assert.True(plan.SelectMany(p => p.Queries).Distinct().Count() <= MicrosoftUpdateCatalogSource.MaxQueries);
        Assert.Equal(20, plan.Count);
    }

    [Fact]
    public void Applies_to_any_windows_pc()
    {
        var source = new MicrosoftUpdateCatalogSource(new HttpClient(new FakeHttpHandler()), new FakeProcessRunner(), NullAppLog.Instance, Path.GetTempPath());
        Assert.True(source.IsSupported(TestSystems.HpEliteBook840G5 with { Manufacturer = "Acme" }));
        Assert.False(source.IsSupported(TestSystems.HpEliteBook840G5 with { Os = OsFamily.Linux }));
    }
}
