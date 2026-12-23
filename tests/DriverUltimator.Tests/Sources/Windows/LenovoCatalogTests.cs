using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;

namespace DriverUltimator.Tests.Sources.Windows;

public class LenovoCatalogTests
{
    private static readonly Uri PackageUrl = new("https://download.lenovo.com/pccbbs/mobiles/n2hdr35w_2_.xml");

    private static LenovoPackage Package() =>
        LenovoCatalog.ParsePackage(XDocument.Parse(Fixture.Read("windows", "lenovo-n2hdr35w_2_.xml")), PackageUrl);

    private static DeviceInfo IntelUhd() => TestSystems.Device(
        @"PCI\VEN_8086&DEV_9B41&SUBSYS_229217AA&REV_02\3&11583659&0&10",
        @"PCI\VEN_8086&DEV_9B41&SUBSYS_229217AA&REV_02",
        @"PCI\VEN_8086&DEV_9B41&SUBSYS_229217AA") with { DeviceClass = "Display" };

    [Fact]
    public void Reads_the_catalog_entries()
    {
        var refs = LenovoCatalog.ParseCatalog(XDocument.Parse(Fixture.Read("windows", "lenovo-20QD_Win10-excerpt.xml")));

        Assert.Equal(3, refs.Count);
        var gfx = refs.Single(r => r.Location == PackageUrl);
        Assert.Equal("Display and Video Graphics", gfx.Category);
        Assert.Equal("4f7fcf860c177160d4bbaf728e3047a69c5a3fcc3d8ccc23e46812ba253f2a72", gfx.Sha256);
    }

    [Fact]
    public void Reads_a_package_descriptor()
    {
        var p = Package();

        Assert.Equal("n2hdr35w", p.Id);
        Assert.Equal("Intel Graphics Driver - 10 (1709 or Later)/11 (21H2 or Later)", p.Title);
        Assert.Equal("30.0.101.1338", p.Version);
        Assert.Equal("30.0.101.1338", Assert.Single(p.DriverBlocks).Version); // from DetectInstall, not the "0.1^" in SeverityOverride
        Assert.Contains(@"PCI\VEN_8086&DEV_9B41&SUBSYS_229217AA", p.HardwareIds);
        Assert.Equal(8, p.HardwareIds.Count);
        Assert.Equal("n2hdr35w.exe /VERYSILENT /DIR=%PACKAGEPATH% /EXTRACT=\"YES\"", p.ExtractCommand);
        Assert.Equal(@"%PACKAGEPATH%\installer.exe -s", p.InstallCommand);
        Assert.Equal([0, 14, 15, 3010], p.InstallReturnCodes);
        Assert.Equal("588D41B86495830763A1E78E56E7E596036F0390A413E7CB82E76459E616B1D4", p.InstallerSha256);
        Assert.Equal(new DateOnly(2022, 5, 7), p.ReleaseDate);
    }

    [Fact]
    public void Nested_driver_blocks_give_each_device_its_own_version()
    {
        var url = new Uri("https://download.lenovo.com/pccbbs/mobiles/dislink1012875_2_.xml");
        var p = LenovoCatalog.ParsePackage(XDocument.Parse(Fixture.Read("windows", "lenovo-dislink1012875_2_.xml")), url);
        var video = new ParsedDevice(TestSystems.Device("video", @"USB\VID_17E9&PID_4340&REV_3101&MI_00", @"USB\VID_17E9&PID_4340&MI_00"));
        var audio = new ParsedDevice(TestSystems.Device("audio", @"USB\VID_17E9&PID_4340&REV_3101&MI_02", @"USB\VID_17E9&PID_4340&MI_02"));

        Assert.Equal(3, p.DriverBlocks.Count);
        Assert.Equal(2, LenovoCatalog.MatchingDevices(p, [video, audio]).Count());
        Assert.Equal("10.1.2875.0", LenovoCatalog.DriverVersionFor(p, video));
        Assert.Equal("10.1.2855.0", LenovoCatalog.DriverVersionFor(p, audio));
        Assert.Equal("10.1.2855.0", LenovoCatalog.ToOffer(p, "Display and Video Graphics", audio, "lenovo", "Lenovo")!.ComparableVersion);
    }

    [Fact]
    public void Offer_points_next_to_the_descriptor()
    {
        var offer = LenovoCatalog.ToOffer(Package(), "Display and Video Graphics", new ParsedDevice(IntelUhd()), "lenovo", "Lenovo official catalog")!;

        Assert.Equal(new Uri("https://download.lenovo.com/pccbbs/mobiles/n2hdr35w.exe"), offer.Download!.Url);
        Assert.Equal("n2hdr35w.exe", offer.Download.FileName);
        Assert.Equal("588D41B86495830763A1E78E56E7E596036F0390A413E7CB82E76459E616B1D4", offer.Download.Sha256);
        Assert.Equal(471107584, offer.Download.SizeBytes);
        Assert.Equal("Lenovo", offer.Download.ExpectedSigner);
        Assert.Equal("30.0.101.1338", offer.ComparableVersion);
        Assert.Equal(IntelUhd().InstanceId, offer.DeviceInstanceId);
        Assert.Equal(InstallMethod.LenovoPackage, offer.Install.Method);
        Assert.Equal(@"%PACKAGEPATH%\installer.exe -s", offer.Install.Arguments);
        Assert.NotNull(offer.Install.ExtractCommand);
        Assert.Equal([0, 14, 15], offer.Install.SuccessExitCodes);
        Assert.Equal([0, 14, 15, 3010], offer.Install.RebootExitCodes); // Reboot type 3: every clean finish needs a restart
        Assert.True(offer.MayRequireReboot);
        Assert.Equal("Lenovo package n2hdr35w", offer.Description);
        Assert.Equal(new Uri("https://download.lenovo.com/pccbbs/mobiles/n2hdr35w.txt"), offer.DetailsUrl);
        Assert.False(offer.IsFirmware);
    }

    [Fact]
    public void Matches_devices_by_prefix_and_ignores_others()
    {
        var parsed = ParsedDevice.From([IntelUhd(), TestSystems.Uhd620]);
        var matches = LenovoCatalog.MatchingDevices(Package(), parsed).ToList();
        Assert.Equal(IntelUhd().InstanceId, Assert.Single(matches).Device.InstanceId);
    }

    [Fact]
    public void Catalog_url_follows_the_windows_generation()
    {
        var win10 = TestSystems.HpEliteBook840G5;
        Assert.Equal(new Uri("https://download.lenovo.com/catalog/20QD_Win10.xml"), LenovoCatalogSource.CatalogUrl("20QD", win10));
        Assert.Equal(new Uri("https://download.lenovo.com/catalog/20QD_Win11.xml"), LenovoCatalogSource.CatalogUrl("20QD", win10 with { WindowsBuild = 22631 }));
    }

    [Fact]
    public async Task End_to_end_verifies_descriptor_checksums()
    {
        using var dir = new TempDir();
        var packageBytes = await File.ReadAllBytesAsync(Fixture.PathOf("windows", "lenovo-n2hdr35w_2_.xml"), TestContext.Current.CancellationToken);
        var goodHash = Convert.ToHexString(SHA256.HashData(packageBytes)).ToLowerInvariant();
        var catalog = $"""
            <?xml version="1.0" encoding="utf-8"?><packages count="2">
              <package><location>{PackageUrl}</location><category>Display and Video Graphics</category><checksum type="sha256">{goodHash}</checksum></package>
              <package><location>https://download.lenovo.com/pccbbs/mobiles/tampered.xml</location><category>Audio</category><checksum type="sha256">{new string('0', 64)}</checksum></package>
            </packages>
            """;
        var handler = new FakeHttpHandler()
            .Add("https://download.lenovo.com/catalog/20QD_Win10.xml", catalog)
            .Add(PackageUrl.AbsoluteUri, packageBytes)
            .Add("https://download.lenovo.com/pccbbs/mobiles/tampered.xml", Encoding.UTF8.GetBytes(Fixture.Read("windows", "lenovo-n2hdr35w_2_.xml")));
        var log = new ListLog();
        var source = new LenovoCatalogSource(new HttpClient(handler), new FakeProcessRunner(), log, dir.Path);
        var system = TestSystems.HpEliteBook840G5 with { Manufacturer = "LENOVO", LenovoMachineType = "20QD" };

        var offers = await source.FindOffersAsync(system, [IntelUhd()], null, TestContext.Current.CancellationToken);

        var offer = Assert.Single(offers);
        Assert.Equal("30.0.101.1338", offer.ComparableVersion);
        Assert.Equal("Display and Video Graphics", offer.Category);
        Assert.Equal(IntelUhd().InstanceId, offer.DeviceInstanceId);
        Assert.Contains(log.Lines, l => l.StartsWith("WARN", StringComparison.Ordinal) && l.Contains("tampered.xml", StringComparison.Ordinal) && l.Contains("SHA-256", StringComparison.Ordinal));
    }

    [Fact]
    public void Applies_to_lenovo_only()
    {
        var source = new LenovoCatalogSource(new HttpClient(new FakeHttpHandler()), new FakeProcessRunner(), NullAppLog.Instance, Path.GetTempPath());
        Assert.True(source.IsSupported(TestSystems.HpEliteBook840G5 with { Manufacturer = "LENOVO" }));
        Assert.False(source.IsSupported(TestSystems.HpEliteBook840G5));
        Assert.False(source.IsSupported(TestSystems.HpEliteBook840G5 with { Manufacturer = "LENOVO", Os = OsFamily.Linux }));
    }

    private static LenovoPackage Descriptor(string folder, string id) =>
        LenovoCatalog.ParsePackage(XDocument.Parse(Fixture.Read(folder, $"lenovo-{id}_2_.xml")), new Uri($"https://download.lenovo.com/pccbbs/mobiles/{id}_2_.xml"));

    private static ParsedDevice Parsed(string name, params string[] ids) => new(TestSystems.Device(name, ids));

    [Fact]
    public void Firmware_filed_under_a_device_category_is_still_firmware()
    {
        // Lenovo's PackageType 4 is firmware, whatever the catalog category says.
        var me = Descriptor("windows", "n2hrg36w"); // "Intel Management Engine Firmware", category chipset
        var retimer = Descriptor("windows", "n32tt09w"); // "Intel Thunderbolt Retimer Firmware", category USB
        var resource = Parsed("retimer", @"UEFI\RES_{AA096A98-94E6-479B-92F7-5771F6F2D96F}");

        Assert.Equal(4, me.PackageType);
        Assert.True(LenovoCatalog.ToOffer(me, "Motherboard Devices Backplanes core chipset onboard video PCIe switches", "lenovo", "Lenovo")!.IsFirmware);
        var offer = LenovoCatalog.ToOffer(retimer, "USB Device FireWire IEEE 1394 Thunderbolt", resource, "lenovo", "Lenovo")!;
        Assert.True(offer.IsFirmware);
        Assert.Equal("1.2.28.0", offer.ComparableVersion);
        Assert.False(LenovoCatalog.IsFirmware(Package(), "Display and Video Graphics"));
    }

    [Theory]
    [InlineData("Intel Thunderbolt NVM Update - 10/11", true)]
    [InlineData("ThinkPad EC Update Utility - 10/11", true)]
    [InlineData("UEFI Capsule for ThinkPad - 11", true)]
    [InlineData("Realtek Audio Driver - 10 (1809 or Later)/11 (21H2 or Later)", false)]
    [InlineData("Intel Wireless LAN Driver - 11 (24H2)", false)]
    public void Firmware_words_in_a_title(string title, bool expected) =>
        Assert.Equal(expected, LenovoCatalog.TitleSaysFirmware(title));

    [Fact]
    public void Packages_that_restart_the_pc_by_themselves_say_so()
    {
        var camera = Descriptor("windows", "n24ci07w"); // Reboot type 1: the package restarts the PC
        var me = Descriptor("windows", "n2hrg36w"); // Reboot type 5: restart straight after
        var lan = Descriptor("windows", "mdetn007da_p620_24h2"); // Reboot type 0

        var cameraOffer = LenovoCatalog.ToOffer(camera, "Camera and Card Reader", "lenovo", "Lenovo")!;
        Assert.Equal(1, camera.RebootType);
        Assert.True(LenovoCatalog.RestartsByItself(camera));
        Assert.Contains("restarts the PC", cameraOffer.Description, StringComparison.Ordinal);
        Assert.Contains(0, cameraOffer.Install.RebootExitCodes);
        Assert.True(LenovoCatalog.RestartsByItself(me));

        var lanOffer = LenovoCatalog.ToOffer(lan, "Networking LAN Ethernet", "lenovo", "Lenovo")!;
        Assert.False(LenovoCatalog.RestartsByItself(lan));
        Assert.False(lanOffer.MayRequireReboot);
        Assert.Equal([3010], lanOffer.Install.RebootExitCodes);
        Assert.Equal("Lenovo package mdetn007da_p620_24h2", lanOffer.Description);
    }

    [Fact]
    public void Hardware_ids_without_a_bus_match_inside_the_device_id()
    {
        // Lenovo lists Realtek codecs as "VEN_10EC&DEV_0257", without "HDAUDIO\FUNC_01&".
        var audio = LenovoCatalog.ParsePackage(XDocument.Parse(Fixture.Read("search", "lenovo-n24au05w_2_.xml")), new Uri("https://download.lenovo.com/pccbbs/mobiles/n24au05w_2_.xml"));
        var codec = Parsed("codec", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0257&SUBSYS_17AA225D&REV_1000", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0257&SUBSYS_17AA225D");

        Assert.Single(LenovoCatalog.MatchingDevices(audio, [codec]));
        Assert.Equal("6.0.9354.1", LenovoCatalog.DriverVersionFor(audio, codec));
        Assert.False(LenovoCatalog.IdMatches("DEV_025", codec));
        Assert.False(LenovoCatalog.IdMatches("VEN_10EC&DEV_02", codec));
        Assert.True(LenovoCatalog.IdMatches(@"HDAUDIO\FUNC_01&VEN_10EC", codec));
        Assert.True(LenovoCatalog.IdMatches("*LEN0268", Parsed("trackpoint", @"ACPI\LEN0268")));
        Assert.True(LenovoCatalog.IdMatches("*LEN0268", Parsed("trackpoint", "*LEN0268")));
        Assert.False(LenovoCatalog.IdMatches("*LEN0268", Parsed("other", @"ACPI\LEN02680")));
    }

    [Fact]
    public void A_device_named_only_in_the_dependencies_is_not_the_device_a_package_replaces_the_driver_of()
    {
        // The IR camera firmware tool needs the camera present; it does not install the camera's driver.
        var firmware = Descriptor("windows", "n24ci07w");
        var camera = Parsed("ir camera", @"USB\VID_04F2&PID_B613&REV_0012&MI_00", @"USB\VID_04F2&PID_B613&MI_00");

        Assert.Contains(@"USB\VID_04F2&PID_B613", firmware.HardwareIds);
        Assert.Empty(LenovoCatalog.MatchingDevices(firmware, [camera]));
    }

    [Fact]
    public void Dependencies_rule_out_missing_hardware_and_the_wrong_windows()
    {
        var videoFeatures = Descriptor("windows", "n24db22w"); // needs an NVIDIA GPU and an Intel GPU
        var intel = Parsed("intel", @"PCI\VEN_8086&DEV_5917&SUBSYS_225D17AA&REV_07");
        var nvidia = Parsed("nvidia", @"PCI\VEN_10DE&DEV_1C91&SUBSYS_225D17AA&REV_A1");

        Assert.False(LenovoCatalog.Applies(videoFeatures, new LenovoTarget(false, 19045, [intel])));
        Assert.Null(LenovoCatalog.Applies(videoFeatures, new LenovoTarget(false, 19045, [intel, nvidia]))); // BIOS level unknown
        Assert.False(LenovoCatalog.Applies(videoFeatures, new LenovoTarget(false, 15063, [intel, nvidia]))); // before 16299

        var lan24H2 = Descriptor("windows", "mdetn007da_p620_24h2"); // Windows 11 build 26100 only
        Assert.NotEqual(false, LenovoCatalog.Applies(lan24H2, new LenovoTarget(true, 26100, null)));
        Assert.False(LenovoCatalog.Applies(lan24H2, new LenovoTarget(true, 22631, null)));
        Assert.False(LenovoCatalog.Applies(lan24H2, new LenovoTarget(false, 19045, null)));
        Assert.NotEqual(false, LenovoCatalog.Applies(lan24H2, new LenovoTarget(true, null, null)));

        var camera = Descriptor("windows", "n24ci07w"); // Windows 10 only
        Assert.False(LenovoCatalog.Applies(camera, new LenovoTarget(true, null, null)));
        Assert.Equal([(26100, 26100)], LenovoCatalog.BuildRanges(lan24H2));
        Assert.Equal([(16299, int.MaxValue), (22000, int.MaxValue)], LenovoCatalog.BuildRanges(videoFeatures));
        Assert.Empty(LenovoCatalog.BuildRanges(camera)); // limited by a Lenovo detection program instead
    }

    [Fact]
    public async Task Scan_offers_the_driver_for_this_windows_build_and_leaves_firmware_tools_off_device_rows()
    {
        using var dir = new TempDir();
        string[] ids = ["n24ci07w", "n24db22w", "mdetn007da_p620_24h2"];
        var handler = new FakeHttpHandler();
        var catalog = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><packages>");
        foreach (var id in ids)
        {
            var bytes = await File.ReadAllBytesAsync(Fixture.PathOf("windows", $"lenovo-{id}_2_.xml"), TestContext.Current.CancellationToken);
            handler.Add($"https://download.lenovo.com/pccbbs/mobiles/{id}_2_.xml", bytes);
            catalog.Append(CultureInfo.InvariantCulture, $"<package><location>https://download.lenovo.com/pccbbs/mobiles/{id}_2_.xml</location><category>Driver</category><checksum type=\"sha256\">{Convert.ToHexString(SHA256.HashData(bytes))}</checksum></package>");
        }

        handler.Add("https://download.lenovo.com/catalog/30E1_Win11.xml", catalog.Append("</packages>").ToString());
        var devices = new[]
        {
            TestSystems.Device("ir camera", @"USB\VID_04F2&PID_B613&REV_0012&MI_00", @"USB\VID_04F2&PID_B613&MI_00") with { DriverVersion = "10.0.19041.1" },
            TestSystems.Device("intel gpu", @"PCI\VEN_8086&DEV_5917&SUBSYS_225D17AA&REV_07") with { DriverVersion = "26.20.100.6000" },
            TestSystems.Device("marvell", @"PCI\VEN_1D6A&DEV_94C0&SUBSYS_94C01D6A&REV_02") with { DriverVersion = "3.1.3.0" },
        };
        var source = new LenovoCatalogSource(new HttpClient(handler), new FakeProcessRunner(), new ListLog(), dir.Path);
        var system = TestSystems.HpEliteBook840G5 with { Manufacturer = "LENOVO", LenovoMachineType = "30E1" };

        var on24H2 = await source.FindOffersAsync(system with { WindowsBuild = 26100 }, devices, null, TestContext.Current.CancellationToken);
        var on23H2 = await source.FindOffersAsync(system with { WindowsBuild = 22631 }, devices, null, TestContext.Current.CancellationToken);

        var lan = Assert.Single(on24H2);
        Assert.Equal("3.1.8.0", lan.ComparableVersion);
        Assert.Equal(devices[2].InstanceId, lan.DeviceInstanceId);
        Assert.Empty(on23H2); // the 24H2 package is for build 26100 only
    }

    [Fact]
    public async Task A_timed_out_descriptor_is_skipped_and_every_descriptor_failing_fails_the_source()
    {
        using var dir = new TempDir();
        var log = new ListLog();
        var timeout = new ThrowingHandler(new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing."));
        var cache = new CatalogCache(new HttpClient(timeout), dir.Path);

        Assert.Null(await LenovoCatalogSource.LoadPackageAsync(cache, log, new LenovoPackageRef(PackageUrl, "Display and Video Graphics", null), TestContext.Current.CancellationToken));
        Assert.Contains(log.Lines, l => l.StartsWith("WARN", StringComparison.Ordinal) && l.Contains("HttpClient.Timeout", StringComparison.Ordinal));

        var handler = new FakeHttpHandler().Add(
            "https://download.lenovo.com/catalog/20QD_Win10.xml",
            $"<packages><package><location>{PackageUrl}</location><category>Audio</category></package></packages>");
        var source = new LenovoCatalogSource(new HttpClient(handler), new FakeProcessRunner(), log, dir.Path);
        var system = TestSystems.HpEliteBook840G5 with { Manufacturer = "LENOVO", LenovoMachineType = "20QD" };
        await Assert.ThrowsAsync<HttpRequestException>(() => source.FindOffersAsync(system, [IntelUhd()], null, TestContext.Current.CancellationToken));
    }

    private sealed class ThrowingHandler(Exception error) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(error);
    }

    /// <summary>Serves a stale copy of a file the first time, then the real one.</summary>
    private sealed class StaleOnceHandler(string stale, string fresh) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request.RequestUri!);
                var body = Requests.Count == 1 ? stale : fresh;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/xml") });
            }
        }
    }

    [Fact]
    public async Task A_stale_copy_of_a_descriptor_is_asked_for_again_past_the_server_cache()
    {
        var fresh = Fixture.Read("windows", "lenovo-n2hdr35w_2_.xml");
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fresh)));
        var handler = new StaleOnceHandler(fresh.Replace("<Package", "<Package stale=\"1\"", StringComparison.Ordinal), fresh);
        using var http = new HttpClient(handler);
        using var dir = new TempDir();
        var log = new ListLog();

        var package = await LenovoCatalogSource.LoadPackageAsync(new CatalogCache(http, dir.Path), log, new LenovoPackageRef(PackageUrl, "Display and Video Graphics", sha), CancellationToken.None);

        Assert.NotNull(package);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(PackageUrl, handler.Requests[0]);
        Assert.Equal(PackageUrl.AbsolutePath, handler.Requests[1].AbsolutePath);
        Assert.StartsWith("?nocache=", handler.Requests[1].Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_descriptor_that_stays_wrong_is_skipped()
    {
        var fresh = Fixture.Read("windows", "lenovo-n2hdr35w_2_.xml");
        var stale = fresh.Replace("<Package", "<Package stale=\"1\"", StringComparison.Ordinal);
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fresh)));
        var handler = new StaleOnceHandler(stale, stale);
        using var http = new HttpClient(handler);
        using var dir = new TempDir();
        var log = new ListLog();

        var package = await LenovoCatalogSource.LoadPackageAsync(new CatalogCache(http, dir.Path), log, new LenovoPackageRef(PackageUrl, "Display and Video Graphics", sha), CancellationToken.None);

        Assert.Null(package);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains(log.Lines, l => l.Contains("skipped", StringComparison.Ordinal));
    }
}
