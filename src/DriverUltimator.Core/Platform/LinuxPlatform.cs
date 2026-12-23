using System.Runtime.Versioning;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Platform.Linux;
using DriverUltimator.Core.Sources.Linux;

namespace DriverUltimator.Core.Platform;

/// <summary>Wires the Linux inventory, sources and installer.</summary>
[SupportedOSPlatform("linux")]
internal static class LinuxPlatform
{
    public static PlatformServices Create(HttpClient http, IAppLog log)
    {
        var runner = new ProcessRunner();
        IDriverSource[] sources =
        [
            new UbuntuDriversSource(runner, log),
            new FwupdSource(runner, log),
            new PackageManagerSource(runner, log),
        ];

        return new PlatformServices(
            PlatformName: "Linux",
            SystemInfo: new LinuxSystemInfoProvider(runner),
            Inventory: new LinuxDeviceInventory(runner, log),
            Sources: sources,
            Downloader: new HttpDownloader(http, log),
            Signatures: new LinuxSignatureVerifier(),
            Installer: new LinuxDriverInstaller(runner, log),
            RestorePoints: new LinuxRestorePointService(runner, log),
            Elevation: new LinuxElevation(),
            Log: log);
    }
}
