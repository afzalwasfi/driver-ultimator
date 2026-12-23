using System.Net;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;
using DriverUltimator.Core.Sources.Windows;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.Search;

public class MicrosoftUpdateCatalogSearchTests
{
    private const string Query = "Intel Wireless-AC 9560";
    private const string DownloadDialogUrl = "https://catalog.update.microsoft.com/DownloadDialog.aspx";

    // Representative rows of the three packages in the excerpt, best first.
    private const string Windows11Build = "8d11d162-3014-42e6-a86d-193f3aafce71";
    private const string Windows10Build = "c9a265f1-fc21-4fe1-905f-b3addc4d5020";
    private const string OlderBuild = "47e7dff3-c68c-4b74-8911-75d6b292ff7c";

    private static IReadOnlyList<MuCatalogRow> Rows(string fixture) => MuCatalogSearchParser.Parse(Fixture.Read("search", fixture));

    private static FakeHttpHandler Handler(string query = Query) => new FakeHttpHandler()
        .Add(MicrosoftUpdateCatalogSource.SearchUrl(query).AbsoluteUri, Fixture.Read("search", "mucatalog-search-ac9560-excerpt.html"), mediaType: "text/html")
        .Add(DownloadDialogUrl, Fixture.Read("windows", "mucatalog-downloaddialog.html"), mediaType: "text/html");

    private static MuCatalogRow Row(string title, string classification, string products, DateOnly date, string? version = "1.0", long size = 1) =>
        new(Guid.NewGuid().ToString(), title, products, classification, date, version, size);

    [Fact]
    public void Rows_of_one_package_become_one_entry_newest_first()
    {
        var packages = MicrosoftUpdateCatalogSearch.Collapse(Rows("mucatalog-search-ac9560-excerpt.html"));

        Assert.Equal([Windows11Build, Windows10Build, OlderBuild], packages.Select(p => p.Row.UpdateId));
        Assert.Equal(["24.70.0.3", "24.70.0.3", "24.50.0.4"], packages.Select(p => p.Row.Version));
        Assert.Equal("For Windows 11, version 22H2 and later", packages[0].Targets);
        Assert.Equal("For Windows 10, version 2004 and later; Windows 11, version 22H2 and later", packages[1].Targets);
    }

    [Fact]
    public void Only_driver_rows_are_kept_and_rows_without_a_version_are_kept_last()
    {
        var rows = Rows("mucatalog-search-other-rows-excerpt.html");
        Assert.Contains(rows, r => r.Classification == "Security Updates");
        Assert.Contains(rows, r => r.Classification == "Updates");

        var packages = MicrosoftUpdateCatalogSearch.Collapse(rows.Concat(Rows("mucatalog-search-ac9560-excerpt.html")));

        Assert.Equal(5, packages.Count);
        Assert.All(packages, p => Assert.StartsWith("Drivers", p.Row.Classification, StringComparison.Ordinal));
        var oldOnes = packages.TakeLast(2).ToList();
        Assert.All(oldOnes, p =>
        {
            Assert.Null(p.Row.Version);
            Assert.False(p.FitsWindows10Or11);
            Assert.Equal("Windows Vista, Windows 7, Windows 8, Windows 8.1 and later drivers", p.Targets);
        });
    }

    [Fact]
    public void Windows_10_or_11_x64_builds_come_before_newer_arm64_and_legacy_ones()
    {
        const string Win10 = "Windows 10, version 1809 and later, Servicing Drivers";
        var arm = Row("Qualcomm - net - arm64 - 2.0", "Drivers (Networking)", Win10, new DateOnly(2026, 12, 1), "2.0");
        var legacy = Row("Legacy - net - 3.0", "Drivers (Networking)", "Windows 7 and later drivers", new DateOnly(2026, 12, 2), "3.0");
        var older = Row("Intel - net - 1.0", "Drivers (Networking)", Win10, new DateOnly(2020, 1, 1), "1.0");
        var newerVersionSameDay = Row("Intel - net - 1.1", "Drivers (Networking)", Win10, new DateOnly(2020, 1, 1), "1.1");

        var packages = MicrosoftUpdateCatalogSearch.Collapse([arm, legacy, older, newerVersionSameDay]);

        Assert.Equal([newerVersionSameDay, older, legacy, arm], packages.Select(p => p.Row));
    }

    [Theory]
    [InlineData("Drivers (Networking)", true)]
    [InlineData("Drivers (Firmware)", true)]
    [InlineData("Drivers (Other Hardware)", true)]
    [InlineData("Firmware", true)]
    [InlineData("Security Updates", false)]
    [InlineData("Critical Updates", false)]
    [InlineData("Updates", false)]
    [InlineData("Feature Packs", false)]
    public void Driver_classifications(string classification, bool expected) =>
        Assert.Equal(expected, MicrosoftUpdateCatalogSearch.IsDriver(classification));

    [Fact]
    public async Task Search_resolves_downloads_for_the_top_packages_only()
    {
        var handler = Handler();
        var search = new MicrosoftUpdateCatalogSearch(new HttpClient(handler), NullAppLog.Instance);

        var offers = await search.SearchAsync($"  {Query} ", 2, null, TestContext.Current.CancellationToken);

        Assert.Equal(2, offers.Count);
        var posts = handler.Requests.Select((r, i) => (Request: r, Body: WebUtility.UrlDecode(handler.Bodies[i]))).Where(x => x.Request.Method == HttpMethod.Post).ToList();
        Assert.Equal(2, posts.Count);
        Assert.Contains(posts, p => p.Body.Contains(Windows11Build, StringComparison.Ordinal));
        Assert.Contains(posts, p => p.Body.Contains(Windows10Build, StringComparison.Ordinal));
        Assert.Equal(MicrosoftUpdateCatalogSource.SearchUrl(Query), handler.Requests[0].RequestUri);

        var offer = offers[1];
        Assert.Equal("mucatalog", offer.SourceId);
        Assert.Equal("Microsoft Update Catalog", offer.SourceName);
        Assert.Equal("Intel net Driver Update (24.70.0.3)", offer.Title);
        Assert.Equal("24.70.0.3", offer.Version);
        Assert.Equal(new DateOnly(2026, 7, 28), offer.ReleaseDate);
        Assert.Null(offer.DeviceInstanceId);
        Assert.Equal("Network", offer.Category);
        Assert.False(offer.IsFirmware);
        Assert.Equal("For Windows 10, version 2004 and later; Windows 11, version 22H2 and later", offer.Description);
        Assert.Equal(InstallMethod.InfCab, offer.Install.Method);
        Assert.Equal(MicrosoftUpdateCatalogSource.DetailsUrl(Windows10Build), offer.DetailsUrl);
        Assert.Equal("Microsoft", offer.Download!.ExpectedSigner);
        Assert.Equal(25725675, offer.Download.SizeBytes);
        Assert.Equal("c2b01130e08b9080181296a7b0d49c9c63327a4f", offer.Download.Sha1, ignoreCase: true);
        Assert.Equal(64, offer.Download.Sha256!.Length);
        Assert.EndsWith(".cab", offer.Download.FileName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hardware_ids_go_straight_to_the_catalog()
    {
        const string HardwareId = @"PCI\VEN_8086&DEV_9DF0";
        var handler = Handler(HardwareId);
        var search = new MicrosoftUpdateCatalogSearch(new HttpClient(handler), NullAppLog.Instance);

        var offers = await search.SearchAsync(HardwareId, 10, null, TestContext.Current.CancellationToken);

        Assert.Equal(3, offers.Count);
        Assert.Equal("https://catalog.update.microsoft.com/Search.aspx?q=PCI%5CVEN_8086%26DEV_9DF0", handler.Requests[0].RequestUri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("  ab  ")]
    public async Task Short_queries_give_nothing_without_asking_the_catalog(string query)
    {
        var handler = Handler();
        var search = new MicrosoftUpdateCatalogSearch(new HttpClient(handler), NullAppLog.Instance);

        Assert.Empty(await search.SearchAsync(query, 10, null, TestContext.Current.CancellationToken));
        Assert.Empty(await search.SearchAsync(Query, 0, null, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_failed_search_throws()
    {
        var handler = new FakeHttpHandler().Add(MicrosoftUpdateCatalogSource.SearchUrl(Query).AbsoluteUri, "busy", HttpStatusCode.ServiceUnavailable);
        var search = new MicrosoftUpdateCatalogSearch(new HttpClient(handler), NullAppLog.Instance);

        await Assert.ThrowsAsync<HttpRequestException>(() => search.SearchAsync(Query, 10, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_package_without_a_download_is_left_out_and_logged()
    {
        var handler = Handler().Add(DownloadDialogUrl, "<html></html>", mediaType: "text/html");
        var log = new ListLog();
        var search = new MicrosoftUpdateCatalogSearch(new HttpClient(handler), log);

        Assert.Empty(await search.SearchAsync(Query, 10, null, TestContext.Current.CancellationToken));
        Assert.Contains(log.Lines, l => l.StartsWith("WARN", StringComparison.Ordinal) && l.Contains(Windows11Build, StringComparison.Ordinal));
    }

    [Fact]
    public void Firmware_rows_are_flagged()
    {
        var row = Row("Panasonic Corporation Firmware Driver Update (15.0.55.2751)", "Drivers (Firmware)", "Windows 10, version 1903 and later, Servicing Drivers", new DateOnly(2026, 1, 1), "15.0.55.2751");
        var package = MicrosoftUpdateCatalogSearch.Collapse([row]).Single();
        var download = MuCatalogDownloadDialog.Parse(Fixture.Read("windows", "mucatalog-downloaddialog.html"))!;

        var offer = MicrosoftUpdateCatalogSearch.ToOffer(package, download);

        Assert.True(offer.IsFirmware);
        Assert.Equal("Firmware", offer.Category);
    }

    [Fact]
    public void Saved_packages_are_named_after_their_title()
    {
        Assert.Equal(
            "Intel - net - 22.200.0.6 (9ca2b92e).cab",
            MicrosoftUpdateCatalogSearch.ReadableFileName("Intel - net - 22.200.0.6", "9ca2b92e-1a13-40b0-b15d-3b593adb613e_171e5219a0b106f2be34e17cd71431024ba84b54.cab"));
        Assert.Equal("Realtek Audio (abc).cab", MicrosoftUpdateCatalogSearch.ReadableFileName("Realtek: Audio?", "abc.cab"));
    }
}
