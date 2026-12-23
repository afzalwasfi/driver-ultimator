using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Abstractions;

/// <summary>Reads SMBIOS / OS details.</summary>
public interface ISystemInfoProvider
{
    Task<SystemInfo> GetAsync(CancellationToken ct);
}

/// <summary>Lists the hardware devices on this machine and their installed drivers.</summary>
public interface IDeviceInventory
{
    Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(CancellationToken ct);
}

/// <summary>
/// One official place drivers come from (a vendor catalog, NVIDIA, fwupd, ...).
/// Implementations must not throw for "nothing found": return an empty list.
/// Network or parse failures may throw; the engine records them per source and carries on.
/// </summary>
public interface IDriverSource
{
    /// <summary>Stable lower-case ID, e.g. "hp".</summary>
    string Id { get; }

    /// <summary>Shown to the user, e.g. "HP official catalog".</summary>
    string DisplayName { get; }

    /// <summary>Whether this source applies to this machine (OS, manufacturer, tools installed).</summary>
    bool IsSupported(SystemInfo system);

    Task<IReadOnlyList<DriverOffer>> FindOffersAsync(
        SystemInfo system,
        IReadOnlyList<DeviceInfo> devices,
        IProgress<string>? status,
        CancellationToken ct);
}

/// <summary>Downloads a file and verifies its hash. Throws <see cref="InvalidDataException"/> on hash mismatch.</summary>
public interface IDownloader
{
    Task<string> DownloadAsync(DownloadSpec spec, string destinationDirectory, IProgress<DownloadProgress>? progress, CancellationToken ct);
}

/// <summary>Checks a downloaded file's digital signature.</summary>
public interface ISignatureVerifier
{
    /// <summary>False on platforms where signatures are not checked (Linux packages are verified by the package manager).</summary>
    bool IsSupported { get; }

    SignatureResult Verify(string filePath, string? expectedSigner);
}

/// <summary>Installs one already-downloaded and verified offer.</summary>
public interface IDriverInstaller
{
    Task<InstallResult> InstallAsync(DriverOffer offer, string? downloadedFile, string workDirectory, IProgress<InstallProgress>? progress, CancellationToken ct);
}

public interface IRestorePointService
{
    bool IsSupported { get; }

    /// <summary>Creates a system restore point. Returns false (and logs why) if Windows refused.</summary>
    Task<bool> CreateAsync(string description, CancellationToken ct);
}

public interface IElevation
{
    /// <summary>True when running as administrator (Windows) or when installs can escalate via pkexec (Linux).</summary>
    bool CanInstall { get; }

    bool IsElevated { get; }

    /// <summary>Restart this app elevated with the given arguments. Returns false if the user declined.</summary>
    bool TryRelaunchElevated(IReadOnlyList<string> arguments);
}

/// <summary>Runs external programs. Swappable in tests so parsers can be fed fixture output.</summary>
public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct, string? workingDirectory = null);
}

public interface IAppLog
{
    void Info(string message);

    void Warn(string message);

    void Error(string message, Exception? exception = null);
}
