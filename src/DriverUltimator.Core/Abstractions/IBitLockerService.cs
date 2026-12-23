namespace DriverUltimator.Core.Abstractions;

/// <summary>Whether BitLocker protects the Windows drive.</summary>
public enum BitLockerProtection
{
    /// <summary>Not encrypted, or protection is already suspended.</summary>
    Off,

    On,

    /// <summary>The status could not be read (not running as administrator, WMI and manage-bde both failed).</summary>
    Unknown,
}

/// <summary>
/// Reads BitLocker protection on the Windows drive and suspends it for one restart before firmware updates,
/// so the PC does not stop at the recovery screen afterwards. Implementations never decrypt the drive, never
/// remove key protectors and never read or log a recovery key.
/// </summary>
public interface IBitLockerService
{
    /// <summary>False where there is no BitLocker (Linux, the demo).</summary>
    bool IsSupported { get; }

    /// <summary>Never throws for a status it can't read: that is <see cref="BitLockerProtection.Unknown"/>.</summary>
    Task<BitLockerProtection> GetProtectionAsync(CancellationToken ct);

    /// <summary>
    /// Suspends protection until the next restart, after which Windows turns it back on by itself.
    /// Returns false (and logs why) when it could not.
    /// </summary>
    Task<bool> SuspendForOneRestartAsync(CancellationToken ct);
}

/// <summary>For platforms without BitLocker: reports it off and never does anything.</summary>
public sealed class NoBitLockerService : IBitLockerService
{
    public static readonly NoBitLockerService Instance = new();

    private NoBitLockerService()
    {
    }

    public bool IsSupported => false;

    public Task<BitLockerProtection> GetProtectionAsync(CancellationToken ct) => Task.FromResult(BitLockerProtection.Off);

    public Task<bool> SuspendForOneRestartAsync(CancellationToken ct) => Task.FromResult(false);
}
