using DriverUltimator.Cli;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform;
using DriverUltimator.Core.Search;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.Cli;

/// <summary>What one dutool run printed and returned.</summary>
internal sealed record CliRun(int ExitCode, string Out, string Err);

internal static class CliHarness
{
    public static async Task<CliRun> RunAsync(PlatformServices? services, params string[] args) =>
        await RunAsync(services, CancellationToken.None, args);

    public static async Task<CliRun> RunAsync(PlatformServices? services, CancellationToken ct, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await CliApp.RunAsync(
            args,
            _ => services ?? throw new InvalidOperationException("This command should not need platform services."),
            stdout,
            stderr,
            ct);
        return new CliRun(code, stdout.ToString(), stderr.ToString());
    }

    public static readonly SystemInfo HpSystem = new()
    {
        Os = OsFamily.Windows,
        OsName = "Windows 11 Pro",
        OsVersion = "10.0.26100",
        WindowsBuild = 26100,
        Architecture = "x64",
        Manufacturer = "HP",
        Model = "HP EliteBook 840 G5",
        BaseboardProduct = "83B2",
    };

    public static DeviceInfo Device(string id, string name, string? version = "1.0.0.0", DeviceState state = DeviceState.Ok) => new()
    {
        InstanceId = id,
        Name = name,
        DeviceClass = "Net",
        DriverVersion = state == DeviceState.MissingDriver ? null : version,
        DriverProvider = "Intel",
        State = state,
    };

    public static DriverOffer Offer(string title, string version, string? deviceId = null, bool firmware = false, bool download = true) => new()
    {
        SourceId = "hp",
        SourceName = "HP official catalog",
        Title = title,
        Version = version,
        ReleaseDate = new DateOnly(2026, 10, 7),
        DeviceInstanceId = deviceId,
        Category = firmware ? "BIOS" : "Network",
        IsFirmware = firmware,
        Download = download
            ? new DownloadSpec { Url = new Uri("https://ftp.hp.com/pub/softpaq/" + Uri.EscapeDataString(title) + ".exe"), FileName = string.Concat(title.Where(char.IsLetterOrDigit)) + ".exe", ExpectedSigner = "HP Inc." }
            : null,
        DetailsUrl = new Uri("https://support.hp.com/"),
        Install = new InstallSpec { Method = InstallMethod.HpSoftPaq },
    };

    public static PlatformServices Services(
        IReadOnlyList<DeviceInfo>? devices = null,
        IReadOnlyList<IDriverSource>? sources = null,
        DriverFinder? finder = null,
        IDownloader? downloader = null)
    {
        var fake = new FakePlatform(devices ?? []);
        return new PlatformServices("Test", fake, fake, sources ?? [], downloader ?? new WritingDownloader(), fake, fake, fake, fake, new ListLog())
        {
            Finder = finder,
        };
    }
}

/// <summary>Everything except downloading. Installing and restore points throw: dutool must never reach them.</summary>
internal sealed class FakePlatform(IReadOnlyList<DeviceInfo> devices) : ISystemInfoProvider, IDeviceInventory, ISignatureVerifier, IDriverInstaller, IRestorePointService, IElevation
{
    public bool IsSupported => true;

    public bool CanInstall => true;

    public bool IsElevated => false;

    public Task<SystemInfo> GetAsync(CancellationToken ct) => Task.FromResult(CliHarness.HpSystem);

    public Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(CancellationToken ct) => Task.FromResult(devices);

    public SignatureResult Verify(string filePath, string? expectedSigner) => new(true, expectedSigner, null);

    public Task<InstallResult> InstallAsync(DriverOffer offer, string? downloadedFile, string workDirectory, IProgress<InstallProgress>? progress, CancellationToken ct) =>
        throw new InvalidOperationException("dutool must never install.");

    public Task<bool> CreateAsync(string description, CancellationToken ct) =>
        throw new InvalidOperationException("dutool must never create restore points.");

    public bool TryRelaunchElevated(IReadOnlyList<string> arguments) =>
        throw new InvalidOperationException("dutool must never elevate.");
}

internal sealed class WritingDownloader : IDownloader
{
    public List<string> Saved { get; } = [];

    public Task<string> DownloadAsync(DownloadSpec spec, string destinationDirectory, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(destinationDirectory, spec.FileName);
        File.WriteAllText(path, "package");
        Saved.Add(spec.FileName);
        return Task.FromResult(path);
    }
}

internal sealed class FakeSource(Func<CancellationToken, Task<IReadOnlyList<DriverOffer>>> find, string id = "hp") : IDriverSource
{
    public FakeSource(params DriverOffer[] offers)
        : this(_ => Task.FromResult<IReadOnlyList<DriverOffer>>(offers))
    {
    }

    public string Id => id;

    public string DisplayName => id == "hp" ? "HP official catalog" : id;

    public bool IsSupported(SystemInfo system) => true;

    public Task<IReadOnlyList<DriverOffer>> FindOffersAsync(SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct) =>
        find(ct);

    public static FakeSource Failing(string id = "nvidia") =>
        new(_ => throw new HttpRequestException("The server did not answer."), id);

    /// <summary>Waits until the scan is cancelled, after saying it started.</summary>
    public static FakeSource Blocking(TaskCompletionSource started) => new(async ct =>
    {
        started.TrySetResult();
        await Task.Delay(Timeout.Infinite, ct);
        return [];
    });
}

internal sealed class FakeCatalog(params ModelMatch[] models) : IModelCatalog
{
    public IReadOnlyList<DriverOffer> Drivers { get; init; } = [];

    public string Id => "hp";

    public string DisplayName => "HP official catalog";

    public Task<IReadOnlyList<ModelMatch>> FindModelsAsync(string query, int limit, CancellationToken ct)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Task.FromResult<IReadOnlyList<ModelMatch>>(
            [.. models.Where(m => words.All(w => (m.Name + " " + m.Key).Contains(w, StringComparison.OrdinalIgnoreCase))).Take(limit)]);
    }

    public Task<IReadOnlyList<CatalogOs>> GetOsOptionsAsync(ModelMatch model, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CatalogOs>>(
        [
            new("11.0.24h2", "Windows 11, version 24H2", true, 26100),
            new("10.0.22h2", "Windows 10, version 22H2", false, 19045),
        ]);

    public Task<IReadOnlyList<DriverOffer>> GetDriversAsync(ModelMatch model, CatalogOs os, IProgress<string>? status, CancellationToken ct) =>
        Task.FromResult(Drivers);
}

internal sealed class FakeDriverSearch(params DriverOffer[] drivers) : IDriverSearch
{
    public string Id => "mucatalog";

    public string DisplayName => "Microsoft Update Catalog";

    public Task<IReadOnlyList<DriverOffer>> SearchAsync(string query, int limit, IProgress<string>? status, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<DriverOffer>>([.. drivers.Take(limit)]);
}
