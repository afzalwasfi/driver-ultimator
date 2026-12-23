using System.Net;
using System.Xml.Linq;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;
using DriverUltimator.Core.Sources.Windows;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.Search;

public class HpModelCatalogTests
{
    private const string PlatformListUrl = "https://hpia.hpcloud.hp.com/ref/platformList.cab";
    private const string Reference83b2Url = "https://hpia.hpcloud.hp.com/ref/83b2/83b2_64_10.0.22h2.cab";

    private static string PlatformList => Fixture.Read("search", "hp-platformlist-search-excerpt.xml");

    private static string Reference83b2 => Fixture.Read("search", "hp-ref-83b2-10.0.22h2-excerpt.xml");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (HpModelCatalog Catalog, FakeHttpHandler Http) Create(TempDir dir)
    {
        var handler = new FakeHttpHandler()
            .Add(PlatformListUrl, PlatformList)
            .Add(Reference83b2Url, Reference83b2);
        return (new HpModelCatalog(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path), handler);
    }

    [Fact]
    public async Task Finds_the_elitebook_840_g5_by_name_with_its_platform_key()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);

        var matches = await catalog.FindModelsAsync("EliteBook 840 G5", 10, Ct);

        Assert.Equal(["83B2", "845D"], matches.Select(m => m.Key));
        Assert.Equal("HP EliteBook 840 G5 Notebook PC", matches[0].Name);
        Assert.Contains("HP ZBook 15u G5 Mobile Workstation", matches[0].Aliases);
        Assert.Equal("HP EliteBook 840 G5 Healthcare Edition Notebook PC", matches[1].Name);
        Assert.All(matches, m => Assert.Equal(("hp", "HP"), (m.CatalogId, m.Vendor)));
    }

    [Fact]
    public async Task Platforms_sharing_a_name_are_listed_by_key()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);

        var matches = await catalog.FindModelsAsync("probook 450 g8", 10, Ct);

        Assert.Equal(["87E1", "8A77"], matches.Select(m => m.Key));
        Assert.All(matches, m => Assert.Equal("HP ProBook 450 G8 Notebook PC", m.Name));
    }

    [Fact]
    public async Task Hyphenated_names_match_words_in_any_form()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);

        var match = Assert.Single(await catalog.FindModelsAsync("ProOne 400 G3 20 inch non touch", 10, Ct));

        Assert.Equal("82A6", match.Key);
        Assert.Equal("HP ProOne 400 G3 20-inch Non-Touch All-in-One PC", match.Name);
    }

    [Fact]
    public async Task The_platform_list_is_downloaded_and_parsed_once()
    {
        using var dir = new TempDir();
        var (catalog, http) = Create(dir);

        await catalog.FindModelsAsync("EliteBook", 10, Ct);
        await catalog.FindModelsAsync("83b2", 10, Ct);
        Assert.Empty(await catalog.FindModelsAsync("Pavilion", 10, Ct));

        Assert.Single(http.Requests, r => r.RequestUri!.AbsoluteUri == PlatformListUrl);
    }

    [Fact]
    public async Task A_failed_load_is_not_kept()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler().Add(PlatformListUrl, "busy", HttpStatusCode.ServiceUnavailable);
        var catalog = new HpModelCatalog(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path);

        await Assert.ThrowsAsync<HttpRequestException>(() => catalog.FindModelsAsync("EliteBook", 10, Ct));
        handler.Add(PlatformListUrl, PlatformList);

        Assert.NotEmpty(await catalog.FindModelsAsync("EliteBook", 10, Ct));
    }

    [Fact]
    public async Task Os_options_are_windows_11_first_then_newest_build_first()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);
        var model = (await catalog.FindModelsAsync("83B2", 1, Ct))[0];

        var options = await catalog.GetOsOptionsAsync(model, Ct);

        Assert.Equal(13, options.Count);
        Assert.Equal(new CatalogOs("11.0.22H2", "Windows 11, version 22H2", true, 22621), options[0]);
        Assert.Equal(new CatalogOs("11.0.21H2", "Windows 11, version 21H2", true, 22000), options[1]);
        Assert.Equal(new CatalogOs("10.0.22H2", "Windows 10, version 22H2", false, 19045), options[2]);
        Assert.Contains(new CatalogOs("10.0.2009", "Windows 10, version 20H2", false, 19042), options);
        Assert.Equal(15063, options[^1].Build);
        Assert.Equal(options.OrderByDescending(o => o.IsWindows11).ThenByDescending(o => o.Build), options);
    }

    [Fact]
    public async Task Arm64_only_platforms_have_no_os_options()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);
        var model = Assert.Single(await catalog.FindModelsAsync("EliteBook Ultra G1q", 10, Ct));

        Assert.Equal("8CBE", model.Key);
        Assert.Empty(await catalog.GetOsOptionsAsync(model, Ct));
    }

    [Fact]
    public async Task Lists_every_live_softpaq_of_the_release_end_to_end()
    {
        using var dir = new TempDir();
        var (catalog, http) = Create(dir);
        var model = (await catalog.FindModelsAsync("EliteBook 840 G5", 1, Ct))[0];
        var windows10 = (await catalog.GetOsOptionsAsync(model, Ct)).Single(o => o.Id == "10.0.22H2");
        var status = new List<string>();

        var offers = await catalog.GetDriversAsync(model, windows10, new ListProgress(status), Ct);

        Assert.Equal(10, offers.Count);
        Assert.Contains(http.Requests, r => r.RequestUri!.AbsoluteUri == Reference83b2Url);
        Assert.Contains("Downloading the HP catalog for HP EliteBook 840 G5 Notebook PC", status);
        Assert.All(offers, o =>
        {
            Assert.Null(o.DeviceInstanceId);
            Assert.Equal(("hp", "HP official catalog"), (o.SourceId, o.SourceName));
            Assert.Equal(HpCatalogSource.Signer, o.Download!.ExpectedSigner);
            Assert.NotNull(o.Download.Sha256);
            Assert.Equal(InstallMethod.HpSoftPaq, o.Install.Method);
        });
    }

    [Fact]
    public async Task A_listing_already_read_is_not_read_again()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);
        var model = (await catalog.FindModelsAsync("EliteBook 840 G5", 1, Ct))[0];
        var windows10 = (await catalog.GetOsOptionsAsync(model, Ct)).Single(o => o.Id == "10.0.22H2");
        var status = new List<string>();

        var first = await catalog.GetDriversAsync(model, windows10, null, Ct);
        var again = await catalog.GetDriversAsync(model, windows10, new ListProgress(status), Ct);

        Assert.Same(first, again);
        Assert.Empty(status);
    }

    [Fact]
    public async Task A_listing_and_the_platform_list_are_read_again_once_older_than_the_cache_limit()
    {
        using var dir = new TempDir();
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var handler = new FakeHttpHandler()
            .Add(PlatformListUrl, PlatformList)
            .Add(Reference83b2Url, Reference83b2);
        var catalog = new HpModelCatalog(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path, clock);
        var model = (await catalog.FindModelsAsync("EliteBook 840 G5", 1, Ct))[0];
        var windows10 = (await catalog.GetOsOptionsAsync(model, Ct)).Single(o => o.Id == "10.0.22H2");

        var first = await catalog.GetDriversAsync(model, windows10, null, Ct);
        clock.Advance(TimeSpan.FromHours(23));
        Assert.Same(first, await catalog.GetDriversAsync(model, windows10, null, Ct));
        clock.Advance(TimeSpan.FromHours(2));
        var again = await catalog.GetDriversAsync(model, windows10, null, Ct);

        Assert.NotSame(first, again);
        Assert.Equal(first.Count, again.Count);
        Assert.Equal(2, handler.Requests.Count(r => r.RequestUri!.AbsoluteUri == Reference83b2Url));
        Assert.Equal(2, handler.Requests.Count(r => r.RequestUri!.AbsoluteUri == PlatformListUrl));
    }

    [Fact]
    public async Task Unknown_os_or_another_catalogs_model_is_refused()
    {
        using var dir = new TempDir();
        var (catalog, _) = Create(dir);
        var model = (await catalog.FindModelsAsync("83B2", 1, Ct))[0];

        await Assert.ThrowsAsync<ArgumentException>(() =>
            catalog.GetDriversAsync(model, new CatalogOs("11.0.24H2", "Windows 11, version 24H2", true, 26100), null, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            catalog.GetOsOptionsAsync(model with { CatalogId = "dell" }, Ct));
    }

    private sealed class ListProgress(List<string> lines) : IProgress<string>
    {
        public void Report(string value) => lines.Add(value);
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}

public class HpReferenceCatalogAllOffersTests
{
    private static readonly IReadOnlyList<DriverOffer> Offers =
        HpReferenceCatalog.Parse(XDocument.Parse(Fixture.Read("search", "hp-ref-83b2-10.0.22h2-excerpt.xml"))).AllOffers("hp", "HP official catalog");

    [Fact]
    public void Superseded_softpaqs_are_left_out()
    {
        Assert.DoesNotContain(Offers, o => o.Title == "HP Connection Optimizer");
        Assert.DoesNotContain(Offers, o => o.Title == "HP USB-C Dock G5 - Firmware");
    }

    [Fact]
    public void Live_softpaqs_sharing_a_name_are_kept_as_separate_packages()
    {
        // Four live "HP Pointing Device Driver" SoftPaqs; sp88383 is left out because live sp91849 supersedes it.
        var pointing = Offers.Where(o => o.Title == "HP Pointing Device Driver").ToList();

        Assert.Equal(3, pointing.Count);
        Assert.Equal(3, pointing.Select(o => o.Download!.Url).Distinct().Count());
        Assert.DoesNotContain(pointing, o => o.Download!.FileName == "sp88383.exe");
        Assert.Equal(2, Offers.Count(o => o.Title == "Intel Solid State Drive (SSD) Firmware Update"));
    }

    [Fact]
    public void Softpaqs_replaced_by_a_live_softpaq_are_left_out_unless_they_alone_serve_some_hardware()
    {
        // Real 83B2 Windows 10 22H2 chains, the bracketed SoftPaqs being in Solutions-Superseded:
        // sp86721 > (sp90264) > sp88383 > sp91849 > (sp94796) > sp113523, and sp95765 > (sp99536) > (sp105587) > sp153178.
        // sp91849 is still the SoftPaq HP lists for the older Synaptics touchpads (ACPI\SYN3069).
        var catalog = HpReferenceCatalog.Parse(XDocument.Parse(Fixture.Read("search", "hp-ref-83b2-10.0.22h2-supersedence.xml")));

        var offers = catalog.AllOffers("hp", "HP official catalog");

        Assert.Equal(["sp86721", "sp88383", "sp95765"], catalog.Retired.Order(StringComparer.Ordinal));
        Assert.Equal(
            ["sp113523.exe", "sp91849.exe"],
            offers.Where(o => o.Title == "HP Pointing Device Driver").Select(o => o.Download!.FileName));
        Assert.Equal("sp153178.exe", offers.Single(o => o.Title == "HP Universal Camera Driver").Download!.FileName);
    }

    [Fact]
    public void Offer_carries_the_softpaq_version_checksum_signer_and_installer()
    {
        var video = Offers.Single(o => o.Title == "Intel Video Driver and Control Panel");

        Assert.Equal("31.0.101.2130", video.Version);
        Assert.Null(video.ComparableVersion);
        Assert.Null(video.DriverDate);
        Assert.Null(video.DeviceInstanceId);
        Assert.Equal("Graphics", video.Category);
        Assert.Equal("HP SoftPaq sp155151", video.Description);
        Assert.Equal(new DateOnly(2024, 11, 12), video.ReleaseDate);
        Assert.False(video.IsFirmware);
        Assert.Equal(new Uri("https://ftp.hp.com/pub/softpaq/sp155001-155500/sp155151.exe"), video.Download!.Url);
        Assert.Equal("sp155151.exe", video.Download.FileName);
        Assert.Equal("BCD8788FB01247044A6C0DBCB11E81B09BE0A7499867EA903EA0D3DB7CD0C06A", video.Download.Sha256);
        Assert.Equal(469045424, video.Download.SizeBytes);
        Assert.Equal("HP Inc.", video.Download.ExpectedSigner);
        Assert.Equal("HPUP.exe", video.Install.Arguments);
    }

    [Fact]
    public void Bios_and_firmware_are_flagged_as_firmware()
    {
        var bios = Offers.Single(o => o.Category == "BIOS");

        Assert.Equal("HP Firmware Pack (Q78)", bios.Title);
        Assert.Equal("01.31.00", bios.Version);
        Assert.True(bios.IsFirmware);
        Assert.Equal("\"HpFirmwareUpdRec.exe\" -r -b -s", bios.Install.Arguments);
        Assert.All(Offers.Where(o => o.Category == "Firmware"), o => Assert.True(o.IsFirmware));
        Assert.False(Offers.Single(o => o.Title == "Intel WLAN Driver").IsFirmware);
    }

    [Fact]
    public void Tpm_firmware_filed_as_security_software_is_firmware()
    {
        // 83B2 Windows 10 22H2 lists "HP TPM Firmware (IFX)" under "Software - Security"; Find preselects every
        // offer that is not firmware.
        var offers = HpReferenceCatalog.Parse(XDocument.Parse(Fixture.Read("search", "hp-ref-83b2-10.0.22h2-supersedence.xml")))
            .AllOffers("hp", "HP official catalog");

        var tpm = offers.Single(o => o.Title == "HP TPM Firmware (IFX)");
        Assert.Equal("Software - Security", tpm.Category);
        Assert.True(tpm.IsFirmware);
        Assert.All(offers.Where(o => o.Title != tpm.Title), o => Assert.False(o.IsFirmware));
    }

    [Fact]
    public void Offers_are_ordered_by_category_then_title()
    {
        Assert.Equal("BIOS", Offers[0].Category);
        Assert.Equal(Offers.OrderBy(o => o.Category, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Title, StringComparer.OrdinalIgnoreCase).Select(o => o.Title), Offers.Select(o => o.Title));
    }
}
