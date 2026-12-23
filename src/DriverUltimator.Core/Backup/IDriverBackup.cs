namespace DriverUltimator.Core.Backup;

/// <summary>
/// Copies the installed third-party drivers to a folder before updating, so they can be put back if an
/// update goes wrong. Implementations never throw for expected problems (cancelled, no rights, disk full,
/// tool missing): they return a <see cref="DriverBackupResult"/> with a plain-English message.
/// </summary>
public interface IDriverBackup
{
    /// <summary>False where drivers cannot be exported (Linux).</summary>
    bool IsSupported { get; }

    /// <summary>
    /// Creates "Driver backup yyyy-MM-dd HHmm" inside <paramref name="parentFolder"/> and exports drivers into it.
    /// </summary>
    /// <param name="parentFolder">The folder the user chose; the dated backup folder is created inside it.</param>
    /// <param name="driverNames">
    /// Only these drivers (Windows "oemNN.inf" names, as in <c>DeviceInfo.DriverName</c>), for example the ones an
    /// update is about to replace. Drivers that came with Windows are skipped. Null exports every third-party driver.
    /// </param>
    /// <param name="status">Receives a short line for each step.</param>
    /// <param name="ct">Cancelling stops the export and deletes the unfinished backup folder.</param>
    Task<DriverBackupResult> BackUpAsync(string parentFolder, IReadOnlyList<string>? driverNames, IProgress<string>? status, CancellationToken ct);
}

public enum DriverBackupOutcome
{
    /// <summary>Every driver asked for was exported.</summary>
    Succeeded,

    /// <summary>Some drivers were exported and some were not; see <see cref="DriverBackupResult.Failures"/>.</summary>
    PartlySucceeded,

    /// <summary>Nothing was exported.</summary>
    Failed,

    /// <summary>There were no third-party drivers to export; nothing was created.</summary>
    NothingToBackUp,

    /// <summary>The app is not running as administrator; it can offer to restart elevated.</summary>
    NeedsAdministrator,

    /// <summary>Stopped by the user; the unfinished folder was removed.</summary>
    Cancelled,

    /// <summary>This system cannot export drivers.</summary>
    NotSupported,
}

/// <summary>One driver that could not be exported, and why.</summary>
public sealed record DriverBackupFailure(string Driver, string Reason);

/// <summary>What a backup did.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="ExportedCount">Driver packages found in the backup folder afterwards.</param>
/// <param name="Folder">The dated backup folder, or null when none was kept.</param>
/// <param name="Failures">Drivers that were asked for but are not in the folder.</param>
/// <param name="Message">One or two plain-English sentences for the user.</param>
public sealed record DriverBackupResult(
    DriverBackupOutcome Outcome,
    int ExportedCount,
    string? Folder,
    IReadOnlyList<DriverBackupFailure> Failures,
    string Message)
{
    public bool Succeeded => Outcome is DriverBackupOutcome.Succeeded or DriverBackupOutcome.NothingToBackUp;
}
