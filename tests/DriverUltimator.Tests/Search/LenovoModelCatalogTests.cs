using System.Net;
using System.Xml.Linq;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;
using DriverUltimator.Core.Sources.Windows;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.Search;

public class LenovoModelCatalogTests
{
    private const string Mobiles = "https://download.lenovo.com/pccbbs/mobiles/";

    private static readonly string[] Descriptors = ["n20pb10w", "n24au05w", "n24th13w_ndch", "n24th13w_dch", "n24uj43w"];

    private static IReadOnlyList<ModelMatch> Models() =>
        LenovoModelCatalog.ParseModelList(XDocument.Parse(Fixture.Read("search", "lenovo-catalogv2-excerpt.xml")));

    private static ModelMatch T480 => Models().Single(m => m.Key == "20L6");

    private static ModelMatch Model(string name, string key, params string[] aliases) => new("lenovo", "Lenovo", name, key) { Aliases = aliases };

    private static LenovoModelCatalog Catalog(FakeHttpHandler handler, TempDir dir) =>
        new(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, dir.Path);

    [Fact]
    public void Model_list_gives_one_match_per_model_keyed_by_its_first_machine_type()
    {
        var models = Models();

        Assert.Equal(11, models.Count);
        var t480 = models.Single(m => m.Name == "ThinkPad T480");
        Assert.Equal("lenovo", t480.CatalogId);
        Assert.Equal("Lenovo", t480.Vendor);
        Assert.Equal("20L6", t480.Key);
        Assert.Equal(["20L5"], t480.Aliases);
        Assert.Contains(models, m => m.Name == "ThinkPad X1 Carbon" && m.Key == "20BT");
        Assert.Contains(models, m => m.Name == "ThinkCentre M715Q" && m.Aliases.Count == 7);
    }

    [Fact]
    public void Names_keep_their_machine_types_when_cutting_them_would_leave_two_models_with_one_name()
    {
        var names = Models().Select(m => m.Name).ToList();

        Assert.Contains("ThinkPad X1 Carbon 7TH Gen Type 20QD 20QE", names);
        Assert.Contains("ThinkPad X1 Carbon 7TH Gen Type 20R1 20R2", names);
        Assert.Contains("ThinkCentre M710Q", names);
        Assert.Contains("ThinkCentre M710Q Type 10YC", names);
        Assert.Contains("ThinkPad E14 Gen 5 Type 21JR 21JS", names);
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData("ThinkPad T480")]
    [InlineData("thinkpad-t480!")]
    [InlineData("t480")]
    [InlineData("T 480")]
    [InlineData("20L5")]
    [InlineData("20l6")]
    public void Finds_the_t480_first(string query)
    {
        var found = LenovoModelCatalog.Find(Models(), query, 5);
        Assert.Equal("ThinkPad T480", found[0].Name);
    }

    [Fact]
    public void Every_word_must_match()
    {
        Assert.Equal(["ThinkPad T480", "ThinkPad T480S"], LenovoModelCatalog.Find(Models(), "thinkpad t480", 5).Select(m => m.Name));
        Assert.Equal(2, LenovoModelCatalog.Find(Models(), "carbon 7th", 5).Count);
        Assert.Empty(LenovoModelCatalog.Find(Models(), "thinkpad t999", 5));
        Assert.Empty(LenovoModelCatalog.Find(Models(), " -- ", 5));
    }

    [Fact]
    public void A_shorter_name_wins_among_equal_matches_and_the_limit_is_kept()
    {
        var found = LenovoModelCatalog.Find(Models(), "20L", 2);

        Assert.Equal(2, found.Count);
        Assert.DoesNotContain(found, m => m.Name == "ThinkPad T480S");
    }

    [Fact]
    public void Exact_machine_type_beats_word_start_which_beats_a_match_inside_a_word()
    {
        var exact = Model("ThinkPad T480", "20L6", "20L5");
        var wordStart = Model("X 20L5", "1111");
        var models = new[] { wordStart, exact };

        Assert.Equal([exact, wordStart], LenovoModelCatalog.Find(models, "20l5", 5));

        var inside = Model("T480", "2222");
        var atStart = Model("Model 480 with a long name", "3333");
        Assert.Equal([atStart, inside], LenovoModelCatalog.Find([inside, atStart], "480", 5));
    }

    [Fact]
    public async Task Model_list_is_downloaded_once_and_a_failed_download_is_tried_again()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler();
        var catalog = Catalog(handler, dir);

        await Assert.ThrowsAsync<HttpRequestException>(() => catalog.FindModelsAsync("t480", 5, TestContext.Current.CancellationToken));

        handler.Add(LenovoModelCatalog.ModelListUrl.AbsoluteUri, Fixture.Read("search", "lenovo-catalogv2-excerpt.xml"));
        var first = await catalog.FindModelsAsync("t480", 5, TestContext.Current.CancellationToken);
        var second = await catalog.FindModelsAsync("20QD", 5, TestContext.Current.CancellationToken);

        Assert.Equal("ThinkPad T480", first[0].Name);
        Assert.Equal("ThinkPad X1 Carbon 7TH Gen Type 20QD 20QE", Assert.Single(second).Name);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Empty(await catalog.FindModelsAsync("   ", 5, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Os_options_follow_which_catalogs_exist_across_the_machine_types()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler()
            .Add("https://download.lenovo.com/catalog/20L5_Win11.xml", Fixture.Read("search", "lenovo-20L6_Win10-excerpt.xml"))
            .Add("https://download.lenovo.com/catalog/20L6_Win10.xml", Fixture.Read("search", "lenovo-20L6_Win10-excerpt.xml"));

        var options = await Catalog(handler, dir).GetOsOptionsAsync(T480, TestContext.Current.CancellationToken);

        Assert.Equal(
            [new CatalogOs("20L5_Win11", "Windows 11", true, 22000), new CatalogOs("20L6_Win10", "Windows 10", false, 10240)],
            options);
        Assert.Contains(handler.Requests, r => r.RequestUri!.AbsoluteUri == "https://download.lenovo.com/catalog/20L6_Win11.xml");
    }

    [Fact]
    public async Task No_catalog_gives_no_os_options_but_a_server_error_is_not_taken_for_one()
    {
        using var dir = new TempDir();
        Assert.Empty(await Catalog(new FakeHttpHandler(), dir).GetOsOptionsAsync(T480, TestContext.Current.CancellationToken));

        using var dir2 = new TempDir();
        var failing = new FakeHttpHandler().Add("https://download.lenovo.com/catalog/20L6_Win11.xml", "busy", HttpStatusCode.ServiceUnavailable);
        await Assert.ThrowsAsync<HttpRequestException>(() => Catalog(failing, dir2).GetOsOptionsAsync(T480, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Lists_every_package_once_with_checksum_signer_and_firmware_flag()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler().Add("https://download.lenovo.com/catalog/20L6_Win10.xml", Fixture.Read("search", "lenovo-20L6_Win10-excerpt.xml"));
        foreach (var name in Descriptors)
        {
            handler.Add($"{Mobiles}{name}_2_.xml", await File.ReadAllBytesAsync(Fixture.PathOf("search", $"lenovo-{name}_2_.xml"), TestContext.Current.CancellationToken));
        }

        var status = new List<string>();
        var offers = await Catalog(handler, dir).GetDriversAsync(
            T480, new CatalogOs("20L6_Win10", "Windows 10", false, 10240), new SyncProgress(status), TestContext.Current.CancellationToken);

        // Five descriptors, two of them (DCH and non-DCH) for the same Thunderbolt firmware tool.
        Assert.Equal(["Audio", "BIOS UEFI", "Docking Station and Port Replicator", "USB Device FireWire IEEE 1394 Thunderbolt"], offers.Select(o => o.Category));
        Assert.All(offers, o =>
        {
            Assert.Null(o.DeviceInstanceId);
            Assert.Equal("lenovo", o.SourceId);
            Assert.Equal("Lenovo", o.Download!.ExpectedSigner);
            Assert.Equal(InstallMethod.LenovoPackage, o.Install.Method);
        });

        var audio = offers[0];
        Assert.Equal("Realtek Audio Driver - 10 (1809 or Later)/11 (21H2 or Later)", audio.Title);
        Assert.Equal("6.0.9354.1", audio.Version);
        Assert.Equal(new Uri($"{Mobiles}n24au05w.exe"), audio.Download!.Url);
        Assert.Equal("8C06E6705CDFAD46354DB16B790AEC0E39A89258F95050E3D5DAD09D64C201AE", audio.Download.Sha256);
        Assert.False(audio.IsFirmware);

        Assert.Equal("C71A674E361FF38BEB5F5C8CB442ECA407AFAC5D4E280DC6622C56431959B313", offers[1].Download!.Sha256);
        Assert.True(offers[1].IsFirmware); // BIOS category
        Assert.True(offers[2].IsFirmware); // "USB Hub FW Utility" filed under docking
        Assert.True(offers[3].IsFirmware); // "Thunderbolt Firmware Update Utility" filed under USB
        Assert.Equal(new Uri($"{Mobiles}n24th13w.exe"), offers[3].Download!.Url);

        Assert.Equal(["Downloading the Lenovo catalog", "Reading 5 Lenovo package descriptions"], status);
    }

    [Fact]
    public async Task A_missing_catalog_gives_no_drivers_and_a_made_up_one_is_refused()
    {
        using var dir = new TempDir();
        var catalog = Catalog(new FakeHttpHandler(), dir);

        Assert.Empty(await catalog.GetDriversAsync(T480, new CatalogOs("20L6_Win11", "Windows 11", true, 22000), null, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            catalog.GetDriversAsync(T480, new CatalogOs("../../x", "Windows 11", true, 22000), null, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("ThinkPad Pro Docking Station USB Hub FW Utility (Windows 10 Version 1709 or Later) - 10 [64]", true)]
    [InlineData("Intel Management Engine Firmware - 10/11", true)]
    [InlineData("BIOS Update Utility - 10/11", true)]
    [InlineData("Realtek Audio Driver - 10 (1809 or Later)/11 (21H2 or Later)", false)]
    [InlineData("Intel Software Guard Extensions Device and Software", false)]
    public void Firmware_is_recognised_from_the_title(string title, bool expected) =>
        Assert.Equal(expected, LenovoModelCatalog.TitleSaysFirmware(title));

    /// <summary>Records reports on the calling thread (Progress&lt;T&gt; would post them later).</summary>
    private sealed class SyncProgress(List<string> lines) : IProgress<string>
    {
        public void Report(string value)
        {
            lock (lines)
            {
                lines.Add(value);
            }
        }
    }

    private static (LenovoPackage, DriverOffer) Listed(string folder, string id, string category)
    {
        var package = LenovoCatalog.ParsePackage(XDocument.Parse(Fixture.Read(folder, $"lenovo-{id}_2_.xml")), new Uri($"{Mobiles}{id}_2_.xml"));
        return (package, LenovoCatalog.ToOffer(package, category, "lenovo", "Lenovo")!);
    }

    [Fact]
    public void Packages_replaced_by_a_newer_one_for_the_same_hardware_are_left_out()
    {
        // From the ThinkPad T480 (20L6) Windows 10 catalog: the NXP NFC driver for Windows 10 1709 sits next to
        // the one for 1809 and later, which covers the same device with a newer driver.
        var nfc1709 = Listed("search", "n24wa02w", "Software and Utilities");
        var nfcCurrent = Listed("search", "n24wa04w", "Software and Utilities");

        Assert.Equal([nfcCurrent.Item2], LenovoModelCatalog.WithoutSuperseded([nfc1709, nfcCurrent]));
    }

    [Fact]
    public void Build_specific_and_older_but_higher_numbered_packages_stay()
    {
        // ThinkStation P620 (30E1): "Marvell Lan Driver - 11 (22H2)" is for build 22621 only and "- 11 (24H2)"
        // for 26100 only, so neither replaces the other.
        var lan22H2 = Listed("search", "mdetn005da_p620", "Networking LAN Ethernet");
        var lan24H2 = Listed("windows", "mdetn007da_p620_24h2", "Networking LAN Ethernet");
        Assert.Equal(2, LenovoModelCatalog.WithoutSuperseded([lan22H2, lan24H2]).Count);

        // T480: the "1803 or Earlier" Ethernet driver has the higher number (12.18.9.11) but is older than the
        // "1809 or Later" one (12.18.9.8, released later); a higher number alone must not hide the current one.
        var old = Listed("search", "n24ry02w", "Networking LAN Ethernet");
        var current = Listed("search", "n24rw06w", "Networking LAN Ethernet");
        Assert.Equal(2, LenovoModelCatalog.WithoutSuperseded([old, current]).Count);
    }

    [Fact]
    public async Task A_windows_10_only_package_is_not_listed_for_windows_11()
    {
        using var dir = new TempDir();
        var bytes = await File.ReadAllBytesAsync(Fixture.PathOf("windows", "lenovo-n24ci07w_2_.xml"), TestContext.Current.CancellationToken);
        var catalog = $"<packages><package><location>{Mobiles}n24ci07w_2_.xml</location><category>Camera and Card Reader</category></package></packages>";
        var handler = new FakeHttpHandler()
            .Add("https://download.lenovo.com/catalog/20L6_Win10.xml", catalog)
            .Add("https://download.lenovo.com/catalog/20L6_Win11.xml", catalog)
            .Add($"{Mobiles}n24ci07w_2_.xml", bytes);
        var lenovo = Catalog(handler, dir);

        var win10 = await lenovo.GetDriversAsync(T480, new CatalogOs("20L6_Win10", "Windows 10", false, 10240), null, TestContext.Current.CancellationToken);
        var win11 = await lenovo.GetDriversAsync(T480, new CatalogOs("20L6_Win11", "Windows 11", true, 22000), null, TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(win10).IsFirmware); // PackageType 4, filed under the camera category
        Assert.Empty(win11);
    }

    [Fact]
    public void A_number_on_its_own_matches_the_name_not_a_machine_type()
    {
        ModelMatch[] models =
        [
            new("lenovo", "Lenovo", "ThinkPad X1 Carbon 7th Gen", "20QD") { Aliases = ["20QE"] },
            new("lenovo", "Lenovo", "ThinkPad X1 Carbon Gen 14", "21V7") { Aliases = ["21V8"] },
        ];

        var found = LenovoModelCatalog.Find(models, "x1 carbon gen 7", 10);

        Assert.Equal("20QD", Assert.Single(found).Key);
        Assert.Equal("21V7", Assert.Single(LenovoModelCatalog.Find(models, "21V7", 10)).Key);
        Assert.Equal(2, LenovoModelCatalog.Find(models, "x1 carbon", 10).Count);
    }
}
