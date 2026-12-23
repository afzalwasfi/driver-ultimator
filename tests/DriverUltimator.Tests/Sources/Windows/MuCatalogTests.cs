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
