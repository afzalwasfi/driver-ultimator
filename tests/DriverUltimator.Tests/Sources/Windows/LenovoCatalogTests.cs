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
        Assert.Equal([3010], offer.Install.RebootExitCodes);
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
