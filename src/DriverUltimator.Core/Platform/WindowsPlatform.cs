using System.Runtime.Versioning;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Platform.Windows;
using DriverUltimator.Core.Sources.Windows;

namespace DriverUltimator.Core.Platform;

/// <summary>Wires the Windows inventory, vendor sources and installer.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsPlatform
{
    public static PlatformServices Create(HttpClient http, IAppLog log)
    {
        var runner = new ProcessRunner();
        var cache = AppPaths.CacheDirectory;

        // Vendor catalogs first; the Microsoft Update Catalog is a fallback that only wins when it is newer.
        IDriverSource[] sources =
        [
            new HpCatalogSource(http, runner, log, cache),
            new DellCatalogSource(http, runner, log, cache),
            new LenovoCatalogSource(http, runner, log, cache),
            new NvidiaSource(http, runner, log, cache),
            new MicrosoftUpdateCatalogSource(http, runner, log, cache),
        ];

        return new PlatformServices(
            PlatformName: "Windows",
            SystemInfo: new WindowsSystemInfoProvider(log),
            Inventory: new WindowsDeviceInventory(log),
            Sources: sources,
            Downloader: new HttpDownloader(http, log),
            Signatures: new WindowsSignatureVerifier(log),
            Installer: new WindowsDriverInstaller(runner, log),
            RestorePoints: new WindowsRestorePointService(log),
            Elevation: new WindowsElevation(log),
            Log: log);
    }
}
