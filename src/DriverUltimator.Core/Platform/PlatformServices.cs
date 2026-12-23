using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Search;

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

    /// <summary>Search by PC model or device. Null where search isn't offered (Linux, whose drivers come from packages).</summary>
    public DriverFinder? Finder { get; init; }

    /// <summary>Saves found packages to a folder with the same checks as an install.</summary>
    public DriverSaver CreateDriverSaver() => new(Downloader, Signatures, Log);
}
