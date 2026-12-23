using System.ComponentModel;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Backup;

/// <summary>
/// Exports third-party driver packages from the Windows driver store with "pnputil /export-driver" (Windows 10
/// version 1607 and later), so they can be put back after an update. pnputil's text is translated into the
/// Windows display language, so success is judged only from its exit code and the .inf files that appear
/// on disk, never from its wording.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDriverBackup : IDriverBackup
{
    /// <summary>Windows 10 version 1607, the first with "pnputil /export-driver".</summary>
    public const int MinimumBuild = 14393;

    /// <summary>
    /// Longest backup folder path accepted. pnputil is not long-path aware, and each package lands in a
    /// sub-folder named after its driver store folder (often 50-70 characters) with files nested below it,
    /// so the 260-character limit is reached quickly from a deep folder.
    /// </summary>
    public const int MaxFolderLength = 150;

    /// <summary>Refuse to start with less free space than this; a single graphics driver can be over 1 GB.</summary>
    public const long MinimumFreeBytes = 500L * 1024 * 1024;

    private static readonly TimeSpan EnumerateTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ExportOneTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ExportAllTimeout = TimeSpan.FromMinutes(60);

    private readonly IProcessRunner _runner;
    private readonly IElevation _elevation;
    private readonly IAppLog _log;
    private readonly string _systemDirectory;
    private readonly int _windowsBuild;
    private readonly Func<DateTime> _now;
    private readonly Func<string, long?> _freeBytes;

    public WindowsDriverBackup(IProcessRunner runner, IElevation elevation, IAppLog log)
        : this(runner, elevation, log, SystemDirectory(), Environment.OSVersion.Version.Build, () => DateTime.Now, FreeBytes)
    {
    }

    /// <summary>For tests: a fake system folder, Windows build, clock and free-space check.</summary>
    internal WindowsDriverBackup(
        IProcessRunner runner, IElevation elevation, IAppLog log, string systemDirectory, int windowsBuild, Func<DateTime> now, Func<string, long?> freeBytes)
    {
        _runner = runner;
        _elevation = elevation;
        _log = log;
        _systemDirectory = systemDirectory;
        _windowsBuild = windowsBuild;
        _now = now;
        _freeBytes = freeBytes;
    }

    public bool IsSupported => _windowsBuild >= MinimumBuild;

    private string PnpUtil => Path.Combine(_systemDirectory, "pnputil.exe");

    /// <summary>The distinct third-party ("oemNN.inf") drivers in use by <paramref name="devices"/>.</summary>
    public static IReadOnlyList<string> ThirdPartyDriverNames(IEnumerable<DeviceInfo> devices) =>
        [.. devices.Select(d => d.DriverName).OfType<string>().Where(IsThirdParty).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>"Driver backup 2026-12-23 1405": the dated folder name for a backup made at <paramref name="when"/>.</summary>
    public static string FolderName(DateTime when) => "Driver backup " + when.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture);

    public async Task<DriverBackupResult> BackUpAsync(string parentFolder, IReadOnlyList<string>? driverNames, IProgress<string>? status, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentFolder);
        if (!IsSupported)
        {
            return Result(DriverBackupOutcome.NotSupported, 0, null, [], BackupMessages.OldWindows);
        }

        if (!_elevation.IsElevated)
        {
            return Result(DriverBackupOutcome.NeedsAdministrator, 0, null, [], BackupMessages.NotElevated);
        }

        if (!File.Exists(PnpUtil))
        {
            return Result(DriverBackupOutcome.Failed, 0, null, [], BackupMessages.PnpUtilMissing(PnpUtil));
        }

        IReadOnlyList<string>? only = null;
        if (driverNames is not null)
        {
            only = [.. driverNames.Where(IsThirdParty).Distinct(StringComparer.OrdinalIgnoreCase)];
            foreach (var skipped in driverNames.Where(n => !IsThirdParty(n)))
            {
                _log.Info($"Driver backup: {skipped} came with Windows, so it is not exported.");
            }

            if (only.Count == 0)
            {
                return Result(DriverBackupOutcome.NothingToBackUp, 0, null, [], BackupMessages.NothingSelected);
            }
        }

        var (folder, refused) = PrepareFolder(parentFolder);
        if (folder is null)
        {
            return Result(DriverBackupOutcome.Failed, 0, null, [], refused!);
        }

        try
        {
            return only is null
                ? await ExportAllAsync(folder, status, ct).ConfigureAwait(false)
                : await ExportEachAsync(folder, only, status, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDeleteFolder(folder);
            return Result(DriverBackupOutcome.Cancelled, 0, null, [], BackupMessages.Cancelled);
        }
        catch (TimeoutException)
        {
            return Finish(folder, 0, [], BackupMessages.TimedOut);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        {
            TryDeleteFolder(folder);
            return Result(DriverBackupOutcome.Failed, 0, null, [], BackupMessages.PnpUtilMissing(PnpUtil));
        }
        catch (Win32Exception ex)
        {
            _log.Error("Driver backup: could not start pnputil", ex);
            TryDeleteFolder(folder);
            return Result(DriverBackupOutcome.Failed, 0, null, [], BackupMessages.CouldNotStart(ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error("Driver backup: could not read the backup folder", ex);
            return Finish(folder, 0, [], BackupMessages.ForIoError(ex, folder));
        }
    }

    /// <summary>Checks the chosen folder and creates a new, empty dated folder inside it; or says why it can't.</summary>
    private (string? Folder, string? Refused) PrepareFolder(string parentFolder)
    {
        string parent;
        try
        {
            parent = Path.GetFullPath(parentFolder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (null, BackupMessages.InvalidFolder(parentFolder));
        }

        var baseName = FolderName(_now());
        if (Path.Combine(parent, baseName).Length + " (99)".Length > MaxFolderLength)
        {
            return (null, BackupMessages.PathTooLong(parent));
        }

        if (_freeBytes(parent) is { } free && free < MinimumFreeBytes)
        {
            return (null, BackupMessages.LowSpace(parent, free));
        }

        try
        {
            Directory.CreateDirectory(parent);
            for (var n = 1; n < 100; n++)
            {
                var candidate = Path.Combine(parent, n == 1 ? baseName : $"{baseName} ({n.ToString(CultureInfo.InvariantCulture)})");
                if (!Directory.Exists(candidate) && !File.Exists(candidate))
                {
                    Directory.CreateDirectory(candidate);
                    return (candidate, null);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, BackupMessages.ForIoError(ex, parent));
        }

        return (null, BackupMessages.TooManyBackups(parent));
    }

    /// <summary>
    /// "pnputil /export-driver * folder". The driver list from "pnputil /enum-drivers" says how many packages,
    /// and with which .inf names, should come out; that list is read only for "oemNN.inf" and "name.inf" tokens,
    /// which are never translated.
    /// </summary>
    private async Task<DriverBackupResult> ExportAllAsync(string folder, IProgress<string>? status, CancellationToken ct)
    {
        status?.Report("Listing third-party drivers");
        var list = await _runner.RunAsync(PnpUtil, ["/enum-drivers"], EnumerateTimeout, ct).ConfigureAwait(false);
        IReadOnlyList<DriverPackage>? expected = list.ExitCode == 0 ? DriverStoreList.Parse(list.StandardOutput) : null;
        if (expected is { Count: 0 })
        {
            TryDeleteFolder(folder);
            return Result(DriverBackupOutcome.NothingToBackUp, 0, null, [], BackupMessages.NoThirdPartyDrivers);
        }

        status?.Report(expected is null ? "Backing up all third-party drivers" : $"Backing up {Drivers(expected.Count)}");
        _log.Info($"Driver backup: pnputil /export-driver * \"{folder}\"");
        var run = await _runner.RunAsync(PnpUtil, ["/export-driver", "*", folder], ExportAllTimeout, ct).ConfigureAwait(false);
        _log.Info($"Driver backup: pnputil finished with exit code {run.ExitCode.ToString(CultureInfo.InvariantCulture)}.");

        var found = InfFilesByName(folder);
        int exported;
        var failures = new List<DriverBackupFailure>();
        if (expected is null)
        {
            exported = CountPackages(folder);
        }
        else
        {
            exported = 0;
            foreach (var group in expected.GroupBy(p => p.OriginalName, StringComparer.OrdinalIgnoreCase))
            {
                var onDisk = found.GetValueOrDefault(group.Key);
                exported += Math.Min(onDisk, group.Count());
                failures.AddRange(group.Skip(onDisk).Select(p => new DriverBackupFailure(p.PublishedName, BackupMessages.NotInFolder(p.OriginalName))));
            }
        }

        string? problem = run.ExitCode == 0 ? null : BackupMessages.ForExitCode(run.ExitCode, LowOnSpace(folder));
        if (problem is not null && failures.Count == 0 && expected is not null && exported < expected.Count)
        {
            failures.Add(new DriverBackupFailure("*", problem));
        }

        return Finish(folder, exported, failures, problem);
    }

    /// <summary>"pnputil /export-driver oemNN.inf folder\oemNN" for each driver, so each one is checked on its own.</summary>
    private async Task<DriverBackupResult> ExportEachAsync(string folder, IReadOnlyList<string> names, IProgress<string>? status, CancellationToken ct)
    {
        var exported = 0;
        var failures = new List<DriverBackupFailure>();
        string? problem = null;
        for (var i = 0; i < names.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var name = names[i].ToLowerInvariant();
            var target = Path.Combine(folder, Path.GetFileNameWithoutExtension(name));
            Directory.CreateDirectory(target);
            status?.Report($"Backing up {name} ({(i + 1).ToString(CultureInfo.InvariantCulture)} of {names.Count.ToString(CultureInfo.InvariantCulture)})");
            ProcessResult run;
            try
            {
                run = await _runner.RunAsync(PnpUtil, ["/export-driver", name, target], ExportOneTimeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                TryDeleteFolder(target);
                failures.Add(new DriverBackupFailure(name, BackupMessages.TimedOut));
                continue;
            }

            var hasInf = Directory.EnumerateFiles(target, "*.inf", SearchOption.AllDirectories).Any();
            _log.Info($"Driver backup: pnputil /export-driver {name} finished with exit code {run.ExitCode.ToString(CultureInfo.InvariantCulture)}{(hasInf ? string.Empty : ", no .inf file saved")}.");
            if (run.ExitCode == 0 && hasInf)
            {
                exported++;
                continue;
            }

            // A half-written package is worse than none: it may not install when it is needed.
            TryDeleteFolder(target);
            var reason = run.ExitCode == 0 ? BackupMessages.NoFilesSaved : BackupMessages.ForExitCode(run.ExitCode, LowOnSpace(folder));
            failures.Add(new DriverBackupFailure(name, reason));
            if (run.ExitCode is DiskFull or HandleDiskFull || LowOnSpace(folder))
            {
                // Every remaining export would fail the same way.
                problem = reason;
                failures.AddRange(names.Skip(i + 1).Select(n => new DriverBackupFailure(n.ToLowerInvariant(), reason)));
                break;
            }
        }

        return Finish(folder, exported, failures, problem);
    }

    private DriverBackupResult Finish(string folder, int exported, IReadOnlyList<DriverBackupFailure> failures, string? problem)
    {
        if (exported == 0)
        {
            TryDeleteFolder(folder);
            var reason = problem ?? (failures.Count > 0 ? failures[0].Reason : BackupMessages.NoFilesSaved);
            return Result(DriverBackupOutcome.Failed, 0, null, failures, BackupMessages.NothingSaved(reason));
        }

        if (failures.Count == 0 && problem is null)
        {
            return Result(DriverBackupOutcome.Succeeded, exported, folder, failures, BackupMessages.Saved(Drivers(exported), folder));
        }

        return Result(DriverBackupOutcome.PartlySucceeded, exported, folder, failures, BackupMessages.Partly(Drivers(exported), failures.Count, folder, problem));
    }

    private DriverBackupResult Result(DriverBackupOutcome outcome, int exported, string? folder, IReadOnlyList<DriverBackupFailure> failures, string message)
    {
        if (outcome is DriverBackupOutcome.Succeeded or DriverBackupOutcome.NothingToBackUp or DriverBackupOutcome.Cancelled)
        {
            _log.Info("Driver backup: " + message);
        }
        else
        {
            _log.Warn("Driver backup: " + message);
        }

        return new DriverBackupResult(outcome, exported, folder, failures, message);
    }

    private const int DiskFull = 112;
    private const int HandleDiskFull = 39;

    private bool LowOnSpace(string folder) => _freeBytes(folder) is { } free && free < 50L * 1024 * 1024;

    private static bool IsThirdParty(string? infName) => DriverStoreList.IsThirdParty(infName);

    private static string Drivers(int count) => count == 1 ? "1 driver" : $"{count.ToString(CultureInfo.InvariantCulture)} drivers";

    /// <summary>How many times each .inf file name occurs anywhere in the folder.</summary>
    private static Dictionary<string, int> InfFilesByName(string folder) =>
        Directory.EnumerateFiles(folder, "*.inf", SearchOption.AllDirectories)
            .GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key!, g => g.Count(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Without a driver list: each sub-folder holding an .inf is one package, as is each .inf at the top.</summary>
    private static int CountPackages(string folder) =>
        Directory.EnumerateDirectories(folder).Count(d => Directory.EnumerateFiles(d, "*.inf", SearchOption.AllDirectories).Any())
        + Directory.EnumerateFiles(folder, "*.inf").Count();

    private void TryDeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"Could not delete the unfinished backup folder {folder}: {ex.Message}");
        }
    }

    private static long? FreeBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string SystemDirectory()
    {
        // A 32-bit process on 64-bit Windows must use Sysnative to reach the real pnputil.exe.
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return !Environment.Is64BitProcess && Environment.Is64BitOperatingSystem
            ? Path.Combine(windows, "Sysnative")
            : Environment.SystemDirectory;
    }
}

/// <summary>One third-party package in the driver store: its "oemNN.inf" name and the .inf name it was shipped with.</summary>
internal sealed record DriverPackage(string PublishedName, string OriginalName);

/// <summary>
/// Reads "pnputil /enum-drivers" output in any display language. Each package is a block of lines separated by
/// a blank line; the labels are translated but the values are not, so a block's "oemNN.inf" token is the
/// published name and its other .inf token is the original name. Pure.
/// </summary>
internal static partial class DriverStoreList
{
    /// <summary>Third-party packages get "oemNN.inf" names in the driver store; drivers that came with Windows keep their own.</summary>
    public static bool IsThirdParty(string? infName) => infName is not null && OemInfRegex().IsMatch(infName);

    public static IReadOnlyList<DriverPackage> Parse(string output)
    {
        var packages = new List<DriverPackage>();
        foreach (var block in BlankLineRegex().Split(output.Replace("\r\n", "\n", StringComparison.Ordinal)))
        {
            string? published = null;
            string? original = null;
            foreach (Match m in InfTokenRegex().Matches(block))
            {
                var token = m.Value;
                if (published is null && IsThirdParty(token))
                {
                    published = token.ToLowerInvariant();
                }
                else if (original is null)
                {
                    original = token;
                }
            }

            if (published is not null)
            {
                packages.Add(new DriverPackage(published, original ?? published));
            }
        }

        return packages;
    }

    [GeneratedRegex(@"^oem\d+\.inf$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OemInfRegex();

    [GeneratedRegex(@"\n[ \t]*\n")]
    private static partial Regex BlankLineRegex();

    [GeneratedRegex(@"(?<![\w.\-])[\w.\-]+\.inf(?![\w.\-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InfTokenRegex();
}

/// <summary>Plain-English backup messages. Pure.</summary>
internal static class BackupMessages
{
    public const string OldWindows =
        "Backing up drivers needs Windows 10 version 1607 or later. Update Windows, or use a restore point to undo driver changes.";

    public const string NotElevated =
        "Backing up drivers needs administrator rights. Restart Driver Ultimator as administrator and try again.";

    public const string NothingSelected =
        "Nothing to back up: the drivers being replaced came with Windows, and Windows keeps those itself.";

    public const string NoThirdPartyDrivers =
        "Nothing to back up: this PC has no drivers besides the ones that came with Windows.";

    public const string Cancelled = "Backup stopped. The unfinished backup folder was removed.";

    public const string TimedOut = "pnputil took too long and was stopped. Restart your PC and try again.";

    public const string NoFilesSaved = "pnputil finished but saved no driver files.";

    private const string HowToRestore =
        "To put a driver back, open Device Manager, choose the device, Update driver, Browse my computer for drivers, and pick this folder.";

    public static string PnpUtilMissing(string path) =>
        $"Windows' driver tool pnputil was not found at {path}, so drivers can't be backed up. Run 'sfc /scannow' from an administrator command prompt to repair Windows.";

    public static string CouldNotStart(string detail) => $"Windows could not start pnputil: {detail}";

    public static string InvalidFolder(string folder) => $"\"{folder}\" is not a folder Driver Ultimator can use. Choose another folder.";

    public static string PathTooLong(string folder) =>
        $"The folder path is too long for Windows' driver tool: {folder}. Choose a folder nearer the top of the drive, such as C:\\Driver backups.";

    public static string NotAllowed(string folder) => $"Driver Ultimator isn't allowed to save to {folder}. Choose another folder.";

    public static string TooManyBackups(string folder) => $"{folder} already holds many backups from this minute. Wait a minute and try again.";

    public static string LowSpace(string folder, long free) =>
        $"There is only {Megabytes(free)} free where {folder} is. Driver backups can take several gigabytes: free up some space or choose another drive.";

    public static string NotInFolder(string originalName) => $"{originalName} is not in the backup folder.";

    public static string ForIoError(Exception ex, string folder) => ex switch
    {
        PathTooLongException => PathTooLong(folder),
        UnauthorizedAccessException => NotAllowed(folder),
        _ when (ex.HResult & 0xFFFF) is 112 or 39 => DiskFullMessage,
        _ => $"The backup couldn't be written to {folder}. {ex.Message}",
    };

    /// <summary>pnputil returns Win32 error codes (or the matching HRESULTs) when it fails.</summary>
    public static string ForExitCode(int exitCode, bool lowOnSpace)
    {
        var code = exitCode & 0xFFFF;
        if (lowOnSpace || code is 112 or 39)
        {
            return DiskFullMessage;
        }

        return code switch
        {
            5 => NotElevated,
            206 => "A file path was too long for Windows' driver tool. Choose a folder nearer the top of the drive, such as C:\\Driver backups.",
            2 => "Windows couldn't find this driver in its driver store. It may have been removed already.",
            _ => $"pnputil reported error {exitCode.ToString(CultureInfo.InvariantCulture)}.",
        };
    }

    public static string NothingSaved(string reason) => $"No drivers were backed up. {reason}";

    public static string Saved(string drivers, string folder) => $"Backed up {drivers} to {folder}. {HowToRestore}";

    public static string Partly(string drivers, int failed, string folder, string? problem) =>
        $"Backed up {drivers} to {folder}, but " +
        (failed > 0 ? $"{failed.ToString(CultureInfo.InvariantCulture)} could not be saved." : "pnputil reported a problem, so some may be missing or incomplete.") +
        (problem is null ? string.Empty : " " + problem) + " " + HowToRestore;

    private const string DiskFullMessage = "The drive is full. Free up some space or choose another drive, then try again.";

    private static string Megabytes(long bytes) => (bytes / (1024 * 1024)).ToString("N0", CultureInfo.CurrentCulture) + " MB";
}
