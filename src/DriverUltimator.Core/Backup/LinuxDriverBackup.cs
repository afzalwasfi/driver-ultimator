namespace DriverUltimator.Core.Backup;

/// <summary>
/// Linux has no counterpart to exporting a driver package: drivers are kernel modules and firmware shipped in
/// the distribution's packages, so this says so instead of pretending to make a backup.
/// </summary>
public sealed class LinuxDriverBackup : IDriverBackup
{
    public const string NotSupportedMessage =
        "Linux has no driver backup like Windows does: drivers come with the kernel and your distribution's packages. " +
        "To be able to undo an update, install Timeshift; Driver Ultimator takes a snapshot before installing when it is there.";

    public bool IsSupported => false;

    public Task<DriverBackupResult> BackUpAsync(string parentFolder, IReadOnlyList<string>? driverNames, IProgress<string>? status, CancellationToken ct) =>
        Task.FromResult(new DriverBackupResult(DriverBackupOutcome.NotSupported, 0, null, [], NotSupportedMessage));
}
