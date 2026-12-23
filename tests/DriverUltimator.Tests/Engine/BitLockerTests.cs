using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Windows;

namespace DriverUltimator.Tests.Engine;

public class BitLockerTests
{
    private static DriverOffer Driver(string device = "pmc") => new()
    {
        SourceId = "hp",
        SourceName = "HP official catalog",
        Title = "Intel Chipset Installation Utility",
        Version = "10.1.19444.8378",
        DeviceInstanceId = device,
        Download = new DownloadSpec { Url = new Uri($"https://ftp.hp.com/pub/softpaq/{device}.exe"), FileName = device + ".exe" },
        Install = new InstallSpec { Method = InstallMethod.SilentExe, Arguments = "/s" },
    };

    private static DriverOffer Firmware(string device = "bios", string title = "HP System BIOS Update") => new()
    {
        SourceId = "hp",
        SourceName = "HP official catalog",
        Title = title,
        Version = "01.32.00",
        DeviceInstanceId = device,
        IsFirmware = true,
        Download = new DownloadSpec { Url = new Uri($"https://ftp.hp.com/pub/softpaq/{device}.exe"), FileName = device + ".exe" },
        Install = new InstallSpec { Method = InstallMethod.HpSoftPaq, Arguments = "-s" },
    };

    private static async Task<(IReadOnlyList<InstallResult> Results, List<string> Statuses)> Run(Fake fake, FakeBitLocker bitLocker, Log log, params DriverOffer[] offers)
    {
        var statuses = new List<string>();
        var coordinator = new InstallCoordinator(fake, fake, fake, fake, log, bitLocker);
        var results = await coordinator.InstallAsync(offers, createRestorePoint: false, null, new SyncProgress<string>(statuses.Add), TestContext.Current.CancellationToken);
        return (results, statuses);
    }

    [Fact]
    public async Task A_batch_without_firmware_never_touches_BitLocker()
    {
        var fake = new Fake();
        var bitLocker = new FakeBitLocker(BitLockerProtection.On);

        var (results, statuses) = await Run(fake, bitLocker, new Log(), Driver("pmc"), Driver("gpu"));

        Assert.Equal(0, bitLocker.StatusReads);
        Assert.Equal(0, bitLocker.Suspends);
        Assert.All(results, r => Assert.Equal(InstallStage.Succeeded, r.Stage));
        Assert.DoesNotContain(statuses, s => s.Contains("BitLocker", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_firmware_offer_that_only_opens_a_page_does_not_pause_BitLocker()
    {
        var fake = new Fake();
        var bitLocker = new FakeBitLocker(BitLockerProtection.On);
        var page = Firmware() with { Download = null, Install = new InstallSpec { Method = InstallMethod.OpenUrl, Url = new Uri("https://support.hp.com/") } };

        await Run(fake, bitLocker, new Log(), Driver(), page);

        Assert.Equal(0, bitLocker.Suspends);
    }

    [Fact]
    public async Task Protection_on_warns_then_pauses_once_before_the_first_firmware()
    {
        var fake = new Fake();
        var bitLocker = new FakeBitLocker(BitLockerProtection.On) { OnSuspend = () => Assert.Equal(1, fake.Installs) };

        var (results, statuses) = await Run(fake, bitLocker, new Log(), Firmware("bios"), Driver("pmc"), Firmware("me", "Intel Management Engine Firmware"));

        Assert.Equal(1, bitLocker.Suspends);
        Assert.Equal(3, fake.Installs);
        Assert.All(results, r => Assert.Equal(InstallStage.Succeeded, r.Stage));
        var warning = statuses.IndexOf(InstallCoordinator.RecoveryKeyMessage);
        var paused = statuses.IndexOf(InstallCoordinator.BitLockerPausedMessage);
        Assert.True(warning >= 0 && paused > warning, string.Join(" | ", statuses));
        Assert.True(paused < statuses.IndexOf("Installing Intel Management Engine Firmware"), string.Join(" | ", statuses));
    }

    [Fact]
    public async Task Pause_that_fails_skips_the_firmware_and_still_installs_the_drivers()
    {
        var fake = new Fake();
        var bitLocker = new FakeBitLocker(BitLockerProtection.On) { SuspendResult = false };
        var log = new Log();

        var (results, statuses) = await Run(fake, bitLocker, log, Firmware("bios"), Driver("pmc"), Firmware("me", "Intel Management Engine Firmware"), Driver("gpu"));

        Assert.Equal(1, bitLocker.Suspends);
        Assert.Equal(["pmc", "gpu"], fake.Installed);
        Assert.Equal(InstallStage.Succeeded, results.Single(r => r.Offer.DeviceInstanceId == "pmc").Stage);
        Assert.Equal(InstallStage.Succeeded, results.Single(r => r.Offer.DeviceInstanceId == "gpu").Stage);
        Assert.All(results.Where(r => r.Offer.IsFirmware), r =>
        {
            Assert.Equal(InstallStage.Skipped, r.Stage);
            Assert.Equal(InstallCoordinator.BitLockerSkippedMessage, r.Message);
        });
        Assert.Contains(InstallCoordinator.RecoveryKeyMessage, statuses);
        Assert.DoesNotContain(InstallCoordinator.BitLockerPausedMessage, statuses);
        Assert.Contains(log.Lines, l => l.StartsWith("WARN BitLocker could not be paused", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Pause_that_throws_counts_as_failed()
    {
        var fake = new Fake();
        var bitLocker = new FakeBitLocker(BitLockerProtection.On) { SuspendThrows = true };

        var (results, _) = await Run(fake, bitLocker, new Log(), Driver("pmc"), Firmware("bios"));

        Assert.Equal(["pmc"], fake.Installed);
        Assert.Equal(InstallCoordinator.BitLockerSkippedMessage, results.Single(r => r.Offer.IsFirmware).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unknown_status_warns_and_installs_everything_without_pausing(bool statusThrows)
    {
        var fake = new Fake();
        var bitLocker = new FakeBitLocker(BitLockerProtection.Unknown) { StatusThrows = statusThrows };

        var (results, statuses) = await Run(fake, bitLocker, new Log(), Driver("pmc"), Firmware("bios"));

        Assert.Equal(0, bitLocker.Suspends);
        Assert.Equal(["pmc", "bios"], fake.Installed);
        Assert.All(results, r => Assert.Equal(InstallStage.Succeeded, r.Stage));
        Assert.Contains(InstallCoordinator.RecoveryKeyMessage, statuses);
    }

    [Fact]
    public async Task Protection_off_installs_firmware_without_pausing_or_warning()
    {
        var fake = new Fake();
        var bitLocker = new FakeBitLocker(BitLockerProtection.Off);

        var (results, statuses) = await Run(fake, bitLocker, new Log(), Driver("pmc"), Firmware("bios"));

        Assert.Equal(1, bitLocker.StatusReads);
        Assert.Equal(0, bitLocker.Suspends);
        Assert.Equal(["pmc", "bios"], fake.Installed);
        Assert.All(results, r => Assert.Equal(InstallStage.Succeeded, r.Stage));
        Assert.DoesNotContain(InstallCoordinator.RecoveryKeyMessage, statuses);
    }

    [Fact]
    public async Task The_old_constructor_still_installs_firmware()
    {
        var fake = new Fake();
        var coordinator = new InstallCoordinator(fake, fake, fake, fake, new Log());

        var results = await coordinator.InstallAsync([Firmware()], createRestorePoint: false, null, null, TestContext.Current.CancellationToken);

        Assert.Equal(InstallStage.Succeeded, Assert.Single(results).Stage);
    }

    [Theory]
    [InlineData("    Conversion Status:    Used Space Only Encrypted\r\n    Protection Status:    Protection On\r\n", BitLockerProtection.On)]
    [InlineData("    Conversion Status:    Fully Decrypted\r\n    Protection Status:    Protection Off\r\n", BitLockerProtection.Off)]
    [InlineData("    Protection Status:    Protection Off (1 reboots left)\r\n", BitLockerProtection.Off)]
    [InlineData("    Schutzstatus:    Der Schutz ist aktiviert.\r\n", BitLockerProtection.Unknown)]
    [InlineData("", BitLockerProtection.Unknown)]
    public void Manage_bde_status_is_read_only_when_it_is_in_English(string output, BitLockerProtection expected) =>
        Assert.Equal(expected, ManageBdeOutput.ParseProtection(output));

    [Theory]
    [InlineData("C:", true)]
    [InlineData("d:", true)]
    [InlineData("C:' OR '1'='1", false)]
    [InlineData("C:\\", false)]
    public void Only_a_plain_drive_letter_reaches_the_WMI_query(string drive, bool valid) =>
        Assert.Equal(valid, ManageBdeOutput.IsDriveLetter(drive));

    private sealed class FakeBitLocker(BitLockerProtection protection) : IBitLockerService
    {
        public int StatusReads { get; private set; }

        public int Suspends { get; private set; }

        public bool SuspendResult { get; init; } = true;

        public bool SuspendThrows { get; init; }

        public bool StatusThrows { get; init; }

        public Action? OnSuspend { get; init; }

        public bool IsSupported => true;

        public Task<BitLockerProtection> GetProtectionAsync(CancellationToken ct)
        {
            StatusReads++;
            return StatusThrows ? throw new UnauthorizedAccessException("Access denied") : Task.FromResult(protection);
        }

        public Task<bool> SuspendForOneRestartAsync(CancellationToken ct)
        {
            Suspends++;
            OnSuspend?.Invoke();
            return SuspendThrows ? throw new InvalidOperationException("WMI is broken on this PC") : Task.FromResult(SuspendResult);
        }
    }

    private sealed class Fake : IDownloader, ISignatureVerifier, IDriverInstaller, IRestorePointService
    {
        public List<string> Installed { get; } = [];

        public int Installs => Installed.Count;

        public bool IsSupported => false;

        public Task<string> DownloadAsync(DownloadSpec spec, string destinationDirectory, IProgress<DownloadProgress>? progress, CancellationToken ct) =>
            Task.FromResult(Path.Combine(destinationDirectory, spec.FileName));

        public SignatureResult Verify(string filePath, string? expectedSigner) => new(true, expectedSigner, null);

        public Task<InstallResult> InstallAsync(DriverOffer offer, string? downloadedFile, string workDirectory, IProgress<InstallProgress>? progress, CancellationToken ct)
        {
            Installed.Add(offer.DeviceInstanceId!);
            return Task.FromResult(new InstallResult(offer, InstallStage.Succeeded, 0, null));
        }

        public Task<bool> CreateAsync(string description, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class Log : IAppLog
    {
        public List<string> Lines { get; } = [];

        public void Info(string message) => Lines.Add("INFO " + message);

        public void Warn(string message) => Lines.Add("WARN " + message);

        public void Error(string message, Exception? exception = null) => Lines.Add("ERROR " + message);
    }

    /// <summary>Records reports on the calling thread (Progress&lt;T&gt; would post them later).</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
