using System.Net;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;

namespace DriverUltimator.Tests.Sources.Windows;

public class NvidiaVersionTests
{
    [Theory]
    [InlineData("32.0.15.6147", "561.47")]
    [InlineData("31.0.15.8157", "581.57")]
    [InlineData("32.0.15.8278", "582.78")]
    [InlineData("32.0.16.2147", "621.47")]
    [InlineData("31.0.15.5222", "552.22")]
    [InlineData("27.21.14.5671", "456.71")]
    [InlineData("32.0.15.6094", "560.94")]
    [InlineData("30.0.14.0721", "407.21")]
    [InlineData("31.0.101.2130", "121.30")]
    public void Converts_windows_versions(string windows, string expected) =>
        Assert.Equal(expected, NvidiaVersion.FromWindowsVersion(windows));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("621.47")]
    [InlineData("32.0.x.6147")]
    [InlineData("32.0.15.61470")]
    public void Rejects_other_shapes(string? windows) => Assert.Null(NvidiaVersion.FromWindowsVersion(windows));
}

public class NvidiaSourceTests
{
    private static readonly DeviceInfo Rtx = new()
    {
        InstanceId = @"PCI\VEN_10DE&DEV_1F99&SUBSYS_00000000&REV_A1\4&1",
        Name = "NVIDIA GeForce RTX",
        DeviceClass = "Display",
        HardwareIds = [@"PCI\VEN_10DE&DEV_1F99&SUBSYS_00000000&REV_A1"],
        VendorId = "10DE",
        ProductId = "1F99",
        DriverVersion = "32.0.15.6147",
    };

    private static NvidiaSource Source(FakeHttpHandler handler) =>
        new(new HttpClient(handler), new FakeProcessRunner(), NullAppLog.Instance, Path.GetTempPath());

    [Fact]
    public void Parses_the_live_answer()
    {
        var driver = NvidiaDriverResponse.Parse(Fixture.Read("windows", "nvidia-getdispdrvrbydevid-1f99.json"));

        Assert.NotNull(driver);
        Assert.Equal("621.47", driver.Version);
        Assert.Equal("GeForce Game Ready Driver", driver.Name);
        Assert.Equal(new DateOnly(2026, 12, 1), driver.ReleaseDate);
        Assert.Equal(new Uri("https://us.download.nvidia.com/Windows/621.47/621.47-notebook-win10-win11-64bit-international-dch-whql.exe"), driver.DownloadUrl);
        Assert.Equal(new Uri("https://www.nvidia.com/en-us/drivers/details/288951/"), driver.DetailsUrl);
        Assert.False(driver.IsBeta);
    }

    [Fact]
    public void Unknown_device_answer_has_no_driver() =>
        Assert.Null(NvidiaDriverResponse.Parse(Fixture.Read("windows", "nvidia-getdispdrvrbydevid-unknown.json")));

    [Fact]
    public void Lookup_url_carries_the_url_encoded_request()
    {
        var uri = NvidiaSource.LookupUri("1f99", 19045);
        var json = Uri.UnescapeDataString(uri.AbsoluteUri[(uri.AbsoluteUri.LastIndexOf('/') + 1)..]);
        Assert.Equal("""{"dIDa":["1F99_10DE"],"osC":"10.0","osB":"19045","is6":"1","lg":"1033","iLp":"0","prvMd":"0","gcV":"3.27","gIsB":"0","dch":"1","upCRD":"0","isCRD":"0"}""", json);
        Assert.DoesNotContain("{", uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Offers_the_newer_driver_for_an_nvidia_gpu()
    {
        var handler = new FakeHttpHandler().Add(NvidiaSource.LookupUri("1F99", 19045).AbsoluteUri, Fixture.Read("windows", "nvidia-getdispdrvrbydevid-1f99.json"), mediaType: "application/json");

        var offer = Assert.Single(await Source(handler).FindOffersAsync(TestSystems.HpEliteBook840G5, [Rtx, TestSystems.Uhd620], null, TestContext.Current.CancellationToken));

        Assert.Equal("621.47", offer.Version);
        Assert.True(offer.NewerThanInstalled);
        Assert.Equal(Rtx.InstanceId, offer.DeviceInstanceId);
        Assert.Equal("Graphics", offer.Category);
        Assert.Equal("621.47-notebook-win10-win11-64bit-international-dch-whql.exe", offer.Download!.FileName);
        Assert.Equal("NVIDIA Corporation", offer.Download.ExpectedSigner);
        Assert.Equal(InstallMethod.NvidiaSetup, offer.Install.Method);
    }

    [Fact]
    public async Task Installed_equal_version_is_not_newer()
    {
        var handler = new FakeHttpHandler().Add(NvidiaSource.LookupUri("1F99", 19045).AbsoluteUri, Fixture.Read("windows", "nvidia-getdispdrvrbydevid-1f99.json"));
        var current = Rtx with { DriverVersion = "32.0.16.2147" };

        var offer = Assert.Single(await Source(handler).FindOffersAsync(TestSystems.HpEliteBook840G5, [current], null, TestContext.Current.CancellationToken));
        Assert.False(offer.NewerThanInstalled);
    }

    [Fact]
    public void Missing_or_generic_driver_counts_as_older()
    {
        Assert.True(NvidiaSource.IsNewerThanInstalled("621.47", Rtx with { DriverVersion = null }));
        Assert.True(NvidiaSource.IsNewerThanInstalled("621.47", Rtx with { DriverVersion = "10.0.19041.868", UsesGenericDriver = true }));
    }

    [Fact]
    public async Task Beta_drivers_are_skipped()
    {
        var json = Fixture.Read("windows", "nvidia-getdispdrvrbydevid-1f99.json").Replace("\"IsBeta\":  0", "\"IsBeta\":  1", StringComparison.Ordinal);
        Assert.Contains("\"IsBeta\":  1", json, StringComparison.Ordinal);
        var handler = new FakeHttpHandler().Add(NvidiaSource.LookupUri("1F99", 19045).AbsoluteUri, json);

        Assert.Empty(await Source(handler).FindOffersAsync(TestSystems.HpEliteBook840G5, [Rtx], null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Unknown_gpu_gives_no_offers_rather_than_an_error()
    {
        var handler = new FakeHttpHandler().Add(NvidiaSource.LookupUri("1F99", 19045).AbsoluteUri, Fixture.Read("windows", "nvidia-getdispdrvrbydevid-unknown.json"), HttpStatusCode.NotFound);
        Assert.Empty(await Source(handler).FindOffersAsync(TestSystems.HpEliteBook840G5, [Rtx], null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Non_nvidia_devices_are_not_looked_up()
    {
        var handler = new FakeHttpHandler();
        Assert.Empty(await Source(handler).FindOffersAsync(TestSystems.HpEliteBook840G5, [TestSystems.Uhd620], null, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }
}
