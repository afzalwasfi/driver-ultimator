using DriverUltimator.App.Settings;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform;
using DriverUltimator.Core.Search;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.App;

/// <summary>
/// A PC for view model tests: no delays, no system calls. Downloads write a small file, and can be held
/// open with <see cref="HoldDownloads"/> so a test can look at the page mid-download.
/// </summary>
internal sealed class FakeMachine : ISystemInfoProvider, IDeviceInventory, IDownloader, ISignatureVerifier, IDriverInstaller, IRestorePointService, IElevation
{
    private TaskCompletionSource? _release;

    public SystemInfo System { get; set; } = TestSystems.HpEliteBook840G5;

    public IReadOnlyList<DeviceInfo> Devices { get; set; } = [];

    public bool CanInstall { get; set; } = true;

    public bool IsElevated { get; set; } = true;

    public bool IsSupported => false;

    public int Downloads { get; private set; }

    /// <summary>Completes when a held download has started.</summary>
    public TaskCompletionSource DownloadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>From now on, each download waits until <see cref="ReleaseDownloads"/> or its cancellation.</summary>
    public void HoldDownloads() => _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ReleaseDownloads() => _release?.TrySetResult();

    public Task<SystemInfo> GetAsync(CancellationToken ct) => Task.FromResult(System);

    public Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(CancellationToken ct) => Task.FromResult(Devices);

    public async Task<string> DownloadAsync(DownloadSpec spec, string destinationDirectory, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        Downloads++;
        if (_release is { } release)
        {
            DownloadStarted.TrySetResult();
            await release.Task.WaitAsync(ct);
        }

        var path = Path.Combine(destinationDirectory, spec.FileName);
        await File.WriteAllTextAsync(path, "package", ct);
        return path;
    }

    public SignatureResult Verify(string filePath, string? expectedSigner) => new(true, expectedSigner, null);

    /// <summary>What each install returns; every driver installs cleanly unless set.</summary>
    public Func<DriverOffer, InstallResult>? InstallResult { get; set; }

    public Task<InstallResult> InstallAsync(DriverOffer offer, string? downloadedFile, string workDirectory, IProgress<InstallProgress>? progress, CancellationToken ct) =>
        Task.FromResult(InstallResult?.Invoke(offer) ?? new InstallResult(offer, InstallStage.Succeeded, 0, null));

    public Task<bool> CreateAsync(string description, CancellationToken ct) => Task.FromResult(true);

    public bool TryRelaunchElevated(IReadOnlyList<string> arguments) => false;
}

/// <summary>Offers a fixed list of drivers to a scan.</summary>
internal sealed class FakeSource(params DriverOffer[] offers) : IDriverSource
{
    public string Id => "hp";

    public string DisplayName => "HP official catalog";

    public bool IsSupported(SystemInfo system) => true;

    public Task<IReadOnlyList<DriverOffer>> FindOffersAsync(SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<DriverOffer>>(offers);
}

/// <summary>
/// A model catalog that records every query. It matches by name, by key, or both, so a test can make
/// a search by name miss. <see cref="HoldDrivers"/> makes the next driver list wait, ignoring cancellation.
/// </summary>
internal sealed class FakeCatalog(params ModelMatch[] models) : IModelCatalog
{
    private TaskCompletionSource? _release;

    public string Id => "hp";

    public string DisplayName => "HP official catalog";

    public bool MatchNames { get; set; } = true;

    public List<string> Queries { get; } = [];

    public IReadOnlyList<DriverOffer> Drivers { get; set; } = [];

    public TaskCompletionSource DriversRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void HoldDrivers() => _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ReleaseDrivers() => _release?.TrySetResult();

    public Task<IReadOnlyList<ModelMatch>> FindModelsAsync(string query, int limit, CancellationToken ct)
    {
        lock (Queries)
        {
            Queries.Add(query);
        }

        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Task.FromResult<IReadOnlyList<ModelMatch>>(
        [
            .. models.Where(m => string.Equals(m.Key, query, StringComparison.OrdinalIgnoreCase)
                || (MatchNames && words.All(w => m.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))).Take(limit),
        ]);
    }

    public Task<IReadOnlyList<CatalogOs>> GetOsOptionsAsync(ModelMatch model, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CatalogOs>>(
        [
            new("11", "Windows 11, version 24H2", true, 26100),
            new("10", "Windows 10, version 22H2", false, 19045),
        ]);

    public async Task<IReadOnlyList<DriverOffer>> GetDriversAsync(ModelMatch model, CatalogOs os, IProgress<string>? status, CancellationToken ct)
    {
        DriversRequested.TrySetResult();
        if (_release is { } release)
        {
            // Like a catalog that finishes parsing after the user moved on: the token is not checked.
            await release.Task;
        }

        return Drivers;
    }
}

/// <summary>
/// Runs Avalonia's UI dispatcher jobs on one thread, as the app's UI thread would. The dispatcher belongs
/// to the thread that first uses it, so this thread must touch it before any view model does.
/// </summary>
internal static class UiThread
{
    private static readonly Lazy<Thread> Pump = new(Start);

    public static void EnsureRunning() => _ = Pump.Value;

    private static Thread Start()
    {
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var dispatcher = Avalonia.Threading.Dispatcher.UIThread;
            ready.Set();
            while (true)
            {
                dispatcher.RunJobs();
                Thread.Sleep(5);
            }
        })
        {
            IsBackground = true,
            Name = "Test UI thread",
        };
        thread.Start();
        ready.Wait();
        return thread;
    }
}

internal static class AppTest
{
    public static readonly ModelMatch EliteBook840 = new("hp", "HP", "HP EliteBook 840 G5 Notebook PC", "83B2");

    public static readonly ModelMatch EliteBook850 = new("hp", "HP", "HP EliteBook 850 G5 Notebook PC", "83B2");

    public static readonly ModelMatch ProBook = new("hp", "HP", "HP ProBook 450 G5 Notebook PC", "8378");

    public static PlatformServices Services(FakeMachine machine, DriverFinder? finder = null, params IDriverSource[] sources) =>
        new("Test PC", machine, machine, sources, machine, machine, machine, machine, machine, new ListLog()) { Finder = finder };

    /// <summary>A package. Scan offers carry no download, so an install writes no files.</summary>
    public static DriverOffer Offer(string title, string? deviceId = null, bool firmware = false) => new()
    {
        SourceId = "hp",
        SourceName = "HP official catalog",
        Title = title,
        Version = "2.0",
        Category = firmware ? "BIOS" : "Network",
        IsFirmware = firmware,
        DeviceInstanceId = deviceId,
        Download = deviceId is not null ? null : new DownloadSpec
        {
            Url = new Uri("https://ftp.hp.com/pub/softpaq/" + Uri.EscapeDataString(title) + ".exe"),
            FileName = string.Concat(title.Where(char.IsLetterOrDigit)) + ".exe",
        },
        Install = new InstallSpec { Method = InstallMethod.SilentExe, Arguments = "/s" },
    };

    public static DeviceInfo Device(string id, string name) => new()
    {
        InstanceId = id,
        Name = name,
        DeviceClass = "Net",
        DriverVersion = "1.0",
    };

    public static SettingsStore Settings() => new(Path.Combine(Path.GetTempPath(), "du-tests-settings.json"), new ListLog(), readOnly: true);

    /// <summary>Waits for state that a fire-and-forget command sets on another thread.</summary>
    public static async Task WaitUntil(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }
}
