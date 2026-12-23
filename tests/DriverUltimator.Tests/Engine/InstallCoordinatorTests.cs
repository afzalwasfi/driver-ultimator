using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Tests.Engine;

public class InstallCoordinatorTests
{
    private static DriverOffer Offer(string device, string url, string title = "Intel Chipset Installation Utility") => new()
    {
        SourceId = "hp",
        SourceName = "HP official catalog",
        Title = title,
        Version = "10.1.19444.8378",
        DeviceInstanceId = device,
        Download = new DownloadSpec { Url = new Uri(url), FileName = Path.GetFileName(new Uri(url).LocalPath) },
        Install = new InstallSpec { Method = InstallMethod.SilentExe, Arguments = "/s" },
    };

    [Fact]
    public async Task Package_shared_by_several_devices_installs_once()
    {
        var fake = new Fake();
        var coordinator = new InstallCoordinator(fake, fake, fake, fake, NullAppLog.Instance);
        var offers = new[]
        {
            Offer("pmc", "https://ftp.hp.com/pub/softpaq/sp148947.exe"),
            Offer("smbus", "https://ftp.hp.com/pub/softpaq/sp148947.exe"),
            Offer("lpc", "https://ftp.hp.com/pub/softpaq/sp148947.exe"),
            Offer("wifi", "https://ftp.hp.com/pub/softpaq/sp150000.exe", "Intel WLAN Driver"),
        };

        var results = await coordinator.InstallAsync(offers, createRestorePoint: false, null, null, TestContext.Current.CancellationToken);

        Assert.Equal(2, fake.Installs);
        Assert.Equal(2, fake.Downloads);
        Assert.Equal(4, results.Count);
        Assert.All(results, r => Assert.True(r.Succeeded));
        Assert.Equal(["pmc", "smbus", "lpc", "wifi"], results.Select(r => r.Offer.DeviceInstanceId));
    }

    [Fact]
    public async Task One_failure_does_not_stop_the_batch()
    {
        var fake = new Fake { FailTitle = "Intel WLAN Driver" };
        var coordinator = new InstallCoordinator(fake, fake, fake, fake, NullAppLog.Instance);
        var offers = new[]
        {
            Offer("wifi", "https://ftp.hp.com/pub/softpaq/sp150000.exe", "Intel WLAN Driver"),
            Offer("pmc", "https://ftp.hp.com/pub/softpaq/sp148947.exe"),
        };

        var results = await coordinator.InstallAsync(offers, createRestorePoint: false, null, null, TestContext.Current.CancellationToken);

        // Network drivers install last, so the chipset result comes first.
        Assert.Equal(InstallStage.Succeeded, results.Single(r => r.Offer.DeviceInstanceId == "pmc").Stage);
        Assert.Equal(InstallStage.Failed, results.Single(r => r.Offer.DeviceInstanceId == "wifi").Stage);
        Assert.Equal(["pmc", "wifi"], results.Select(r => r.Offer.DeviceInstanceId));
    }

    private sealed class Fake : IDownloader, ISignatureVerifier, IDriverInstaller, IRestorePointService
    {
        public int Downloads { get; private set; }

        public int Installs { get; private set; }

        public string? FailTitle { get; init; }

        public bool IsSupported => false;

        public Task<string> DownloadAsync(DownloadSpec spec, string destinationDirectory, IProgress<DownloadProgress>? progress, CancellationToken ct)
        {
            Downloads++;
            return Task.FromResult(Path.Combine(destinationDirectory, spec.FileName));
        }

        public SignatureResult Verify(string filePath, string? expectedSigner) => new(true, expectedSigner, null);

        public Task<InstallResult> InstallAsync(DriverOffer offer, string? downloadedFile, string workDirectory, IProgress<InstallProgress>? progress, CancellationToken ct)
        {
            Installs++;
            var stage = offer.Title == FailTitle ? InstallStage.Failed : InstallStage.Succeeded;
            return Task.FromResult(new InstallResult(offer, stage, stage == InstallStage.Failed ? 1 : 0, null));
        }

        public Task<bool> CreateAsync(string description, CancellationToken ct) => Task.FromResult(false);
    }
}
