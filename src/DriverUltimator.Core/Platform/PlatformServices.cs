using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Engine;

namespace DriverUltimator.Core.Platform;

/// <summary>Everything the UI needs, wired for the current OS.</summary>
public sealed record PlatformServices(
    string PlatformName,
    ISystemInfoProvider SystemInfo,
    IDeviceInventory Inventory,
    IReadOnlyList<IDriverSource> Sources,
    IDownloader Downloader,
    ISignatureVerifier Signatures,
    IDriverInstaller Installer,
    IRestorePointService RestorePoints,
    IElevation Elevation,
    IAppLog Log)
{
    public ScanEngine CreateScanEngine() => new(SystemInfo, Inventory, Sources, Log);

    public InstallCoordinator CreateInstallCoordinator() => new(Downloader, Signatures, Installer, RestorePoints, Log);
}
