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

    [Fact]
    public async Task Stopping_lets_the_running_installer_finish_and_skips_the_rest()
    {
        using var stop = new CancellationTokenSource();
        var fake = new Fake { OnInstall = _ => stop.Cancel() };
        var coordinator = new InstallCoordinator(fake, fake, fake, fake, NullAppLog.Instance);
        var offers = new[]
        {
            Offer("pmc", "https://ftp.hp.com/pub/softpaq/sp148947.exe"),
            Offer("gpu", "https://ftp.hp.com/pub/softpaq/sp150001.exe", "Intel Graphics Driver"),
            Offer("wifi", "https://ftp.hp.com/pub/softpaq/sp150000.exe", "Intel WLAN Driver"),
        };

        var results = await coordinator.InstallAsync(offers, createRestorePoint: false, null, null, stop.Token);

        // The installer never gets a token that could kill it halfway.
        Assert.False(Assert.Single(fake.InstallTokens).CanBeCanceled);
        Assert.Equal(1, fake.Downloads);
        Assert.Equal(["pmc", "gpu", "wifi"], results.Select(r => r.Offer.DeviceInstanceId));
        Assert.Equal(InstallStage.Succeeded, results[0].Stage);
        Assert.All(results.Skip(1), r =>
        {
            Assert.Equal(InstallStage.Skipped, r.Stage);
            Assert.Equal(InstallCoordinator.StoppedMessage, r.Message);
        });
    }

    [Fact]
    public async Task Stopping_during_a_download_installs_nothing_more_and_keeps_earlier_results()
    {
        using var stop = new CancellationTokenSource();
        var downloads = 0;
        var fake = new Fake
        {
            OnDownload = () =>
            {
                if (++downloads == 2)
                {
                    stop.Cancel();
                }
            },
        };
        var coordinator = new InstallCoordinator(fake, fake, fake, fake, NullAppLog.Instance);
        var offers = new[]
        {
            Offer("pmc", "https://ftp.hp.com/pub/softpaq/sp148947.exe"),
            Offer("smbus", "https://ftp.hp.com/pub/softpaq/sp148947.exe"),
            Offer("gpu", "https://ftp.hp.com/pub/softpaq/sp150001.exe", "Intel Graphics Driver"),
            Offer("wifi", "https://ftp.hp.com/pub/softpaq/sp150000.exe", "Intel WLAN Driver"),
        };

        var results = await coordinator.InstallAsync(offers, createRestorePoint: false, null, null, stop.Token);

        Assert.Equal(1, fake.Installs);
        Assert.Equal(
            [InstallStage.Succeeded, InstallStage.Succeeded, InstallStage.Skipped, InstallStage.Skipped],
            results.Select(r => r.Stage));
    }

    [Fact]
    public async Task A_restore_point_that_throws_does_not_stop_the_drivers()
    {
        var fake = new Fake();
        var coordinator = new InstallCoordinator(fake, fake, fake, new ThrowingRestorePoints(), NullAppLog.Instance);
        var statuses = new List<string>();

        var results = await coordinator.InstallAsync(
            [Offer("pmc", "https://ftp.hp.com/pub/softpaq/sp148947.exe")],
            createRestorePoint: true,
            null,
            new SyncProgress<string>(statuses.Add),
            TestContext.Current.CancellationToken);

        Assert.Equal(InstallStage.Succeeded, Assert.Single(results).Stage);
        Assert.Contains("Windows did not create a restore point. Continuing.", statuses);
    }

    [Fact]
    public async Task A_downloaded_program_is_signature_checked_whatever_its_file_name()
    {
        // The file name comes from the URL; Windows runs the file as a program anyway.
        var fake = new Fake();
        var verifier = new RejectingVerifier();
        var coordinator = new InstallCoordinator(fake, verifier, fake, fake, NullAppLog.Instance);

        var results = await coordinator.InstallAsync(
            [Offer("pmc", "https://ftp.hp.com/pub/softpaq/download")],
            createRestorePoint: false,
            null,
            null,
            TestContext.Current.CancellationToken);

        Assert.Equal(["download"], verifier.Checked.Select(Path.GetFileName));
        Assert.Equal(InstallStage.Failed, Assert.Single(results).Stage);
        Assert.Equal(0, fake.Installs);
    }

    [Theory]
    [InlineData(InstallMethod.SilentExe, null, true)]
    [InlineData(InstallMethod.HpSoftPaq, null, true)]
    [InlineData(InstallMethod.DellUpdatePackage, null, true)]
    [InlineData(InstallMethod.NvidiaSetup, null, true)]
    [InlineData(InstallMethod.LenovoPackage, "n1cx30w.exe /VERYSILENT /DIR=%PACKAGEPATH%", true)]
    [InlineData(InstallMethod.LenovoPackage, null, false)]
    [InlineData(InstallMethod.InfCab, null, false)]
    [InlineData(InstallMethod.OpenUrl, null, false)]
    public void Methods_that_start_the_download_are_known(InstallMethod method, string? extract, bool runs) =>
        Assert.Equal(runs, InstallCoordinator.RunsDownloadedFile(new InstallSpec { Method = method, ExtractCommand = extract }));

    [Fact]
    public void Packages_with_the_same_source_and_version_get_their_own_folders()
    {
        var audio = Offer("audio", "https://downloads.dell.com/FOLDER1/1/Audio_Driver_A00.EXE") with { SourceId = "dell", Version = "A00" };
        var camera = Offer("camera", "https://downloads.dell.com/FOLDER2/1/Camera_Driver_A00.EXE") with { SourceId = "dell", Version = "A00" };
        var sameAudio = audio with { DeviceInstanceId = "audio2" };

        Assert.NotEqual(InstallCoordinator.WorkDirectoryName(audio), InstallCoordinator.WorkDirectoryName(camera));
        Assert.Equal(InstallCoordinator.WorkDirectoryName(audio), InstallCoordinator.WorkDirectoryName(sameAudio));
        Assert.StartsWith("dell-A00-", InstallCoordinator.WorkDirectoryName(audio), StringComparison.Ordinal);
    }

    private sealed class RejectingVerifier : ISignatureVerifier
    {
        public List<string> Checked { get; } = [];

        public bool IsSupported => true;

        public SignatureResult Verify(string filePath, string? expectedSigner)
        {
            Checked.Add(filePath);
            return new SignatureResult(false, null, "not signed");
        }
    }

    private sealed class ThrowingRestorePoints : IRestorePointService
    {
        public bool IsSupported => true;

        public Task<bool> CreateAsync(string description, CancellationToken ct) =>
            throw new InvalidOperationException("WMI is broken on this PC");
    }

    /// <summary>Records reports on the calling thread (Progress&lt;T&gt; would post them later).</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class Fake : IDownloader, ISignatureVerifier, IDriverInstaller, IRestorePointService
    {
        public int Downloads { get; private set; }

        public int Installs { get; private set; }

        public string? FailTitle { get; init; }

        /// <summary>Runs inside each download, before it checks the token.</summary>
        public Action? OnDownload { get; init; }

        /// <summary>Runs inside each install.</summary>
        public Action<DriverOffer>? OnInstall { get; init; }

        public List<CancellationToken> InstallTokens { get; } = [];

        public bool IsSupported => false;

        public Task<string> DownloadAsync(DownloadSpec spec, string destinationDirectory, IProgress<DownloadProgress>? progress, CancellationToken ct)
        {
            Downloads++;
            OnDownload?.Invoke();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Path.Combine(destinationDirectory, spec.FileName));
        }

        public SignatureResult Verify(string filePath, string? expectedSigner) => new(true, expectedSigner, null);

        public Task<InstallResult> InstallAsync(DriverOffer offer, string? downloadedFile, string workDirectory, IProgress<InstallProgress>? progress, CancellationToken ct)
        {
            Installs++;
            InstallTokens.Add(ct);
            OnInstall?.Invoke(offer);
            var stage = offer.Title == FailTitle ? InstallStage.Failed : InstallStage.Succeeded;
            return Task.FromResult(new InstallResult(offer, stage, stage == InstallStage.Failed ? 1 : 0, null));
        }

        public Task<bool> CreateAsync(string description, CancellationToken ct) => Task.FromResult(false);
    }
}
