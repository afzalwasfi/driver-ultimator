using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Windows;

/// <summary>
/// Installs a downloaded, verified driver package with the method its catalog names (silent exe, HP SoftPaq,
/// Dell Update Package, Lenovo package, NVIDIA setup, INF cab via pnputil, or opening the vendor's page).
/// Each install may take up to 45 minutes; installer output is written to the log.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDriverInstaller : IDriverInstaller
{
    /// <summary>Longest an install may run, across all of its steps.</summary>
    public static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(45);

    /// <summary>
    /// How long to wait before running an installer again after it exited with 1618 (ERROR_INSTALL_ALREADY_RUNNING):
    /// Windows Installer was busy, often still finishing the previous driver's packages or a Windows Update, and
    /// nothing was changed. Configuration Manager retries this code the same way.
    /// </summary>
    public static readonly TimeSpan BusyRetryDelay = TimeSpan.FromMinutes(1);

    /// <summary>Retries after 1618 before giving up.</summary>
    public const int MaxBusyRetries = 5;

    private const int MaxLoggedOutput = 4000;

    private readonly IProcessRunner _runner;
    private readonly IAppLog _log;
    private readonly Func<Uri, bool> _openUrl;
    private readonly string _systemDirectory;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public WindowsDriverInstaller(IProcessRunner runner, IAppLog log)
        : this(runner, log, OpenInBrowser, SystemDirectory())
    {
    }

    /// <summary>For tests: a fake browser launcher, system folder and wait.</summary>
    internal WindowsDriverInstaller(IProcessRunner runner, IAppLog log, Func<Uri, bool> openUrl, string systemDirectory, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _runner = runner;
        _log = log;
        _openUrl = openUrl;
        _systemDirectory = systemDirectory;
        _delay = delay ?? Task.Delay;
    }

    public async Task<InstallResult> InstallAsync(DriverOffer offer, string? downloadedFile, string workDirectory, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(offer);
        var install = offer.Install;
        if (install.Method == InstallMethod.OpenUrl)
        {
            return OpenUrl(offer);
        }

        if (install.Method == InstallMethod.LinuxCommand)
        {
            return Fail(offer, null, "This update is for Linux and cannot be installed on Windows.");
        }

        if (string.IsNullOrEmpty(downloadedFile) || !File.Exists(downloadedFile))
        {
            return Fail(offer, null, "The driver package was not downloaded, so it cannot be installed. Try the update again.");
        }

        Directory.CreateDirectory(workDirectory);
        var run = new Run(this, offer, progress, ct);
        try
        {
            return install.Method switch
            {
                InstallMethod.SilentExe => await SilentExeAsync(run, downloadedFile).ConfigureAwait(false),
                InstallMethod.HpSoftPaq => await HpSoftPaqAsync(run, downloadedFile, workDirectory).ConfigureAwait(false),
                InstallMethod.DellUpdatePackage => await DellAsync(run, downloadedFile, workDirectory).ConfigureAwait(false),
                InstallMethod.LenovoPackage => await LenovoAsync(run, downloadedFile, workDirectory).ConfigureAwait(false),
                InstallMethod.NvidiaSetup => await NvidiaAsync(run, downloadedFile).ConfigureAwait(false),
                InstallMethod.InfCab => await InfCabAsync(run, downloadedFile, workDirectory).ConfigureAwait(false),
                _ => Fail(offer, null, $"Driver Ultimator does not know how to install packages of type {install.Method}."),
            };
        }
        catch (TimeoutException)
        {
            return Fail(offer, null, $"The installer did not finish within {InstallTimeout.TotalMinutes:0} minutes and was stopped. Restart your PC and try again.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 740)
        {
            return Fail(offer, null, "The installer needs administrator rights. Run Driver Ultimator as administrator and try again.");
        }
        catch (Win32Exception ex)
        {
            _log.Error($"Could not start the installer for {offer.Title}", ex);
            return Fail(offer, null, $"Windows could not start the installer: {ex.Message}");
        }
    }

    private async Task<InstallResult> SilentExeAsync(Run run, string file)
    {
        var args = CommandLine.Split(run.Offer.Install.Arguments, firstIsProgram: false);
        var exit = await run.ExecInstallerAsync(() => run.ExecAsync(file, args, Path.GetDirectoryName(file), "Running the installer"), "Running the installer").ConfigureAwait(false);
        return FromExitCode(run.Offer, exit, InstallExitCodes.Map(exit, run.Offer.Install.SuccessExitCodes, run.Offer.Install.RebootExitCodes));
    }

    private async Task<InstallResult> NvidiaAsync(Run run, string file)
    {
        var args = InstallCommands.NvidiaArguments(run.Offer.Install.Arguments);
        var exit = await run.ExecInstallerAsync(() => run.ExecAsync(file, args, Path.GetDirectoryName(file), "Running the NVIDIA installer"), "Running the NVIDIA installer").ConfigureAwait(false);
        return FromExitCode(run.Offer, exit, InstallExitCodes.MapNvidia(exit, run.Offer.Install));
    }

    private async Task<InstallResult> DellAsync(Run run, string file, string workDirectory)
    {
        var exit = await run.ExecInstallerAsync(() => run.ExecAsync(file, InstallCommands.DellArguments(workDirectory), Path.GetDirectoryName(file), "Running the Dell update"), "Running the Dell update").ConfigureAwait(false);
        var stage = InstallExitCodes.MapDell(exit, run.Offer.Install);
        var hint = stage == InstallStage.Failed ? $"Dell's log is at {Path.Combine(workDirectory, "dell.log")}." : null;
        return FromExitCode(run.Offer, exit, stage, hint);
    }

    private async Task<InstallResult> HpSoftPaqAsync(Run run, string file, string workDirectory)
    {
        var silentInstall = run.Offer.Install.Arguments;
        if (string.IsNullOrWhiteSpace(silentInstall))
        {
            return Fail(run.Offer, null, "HP's catalog did not give an install command for this SoftPaq, so it cannot be installed automatically. Open it from HP's website instead.");
        }

        var extractDir = FreshDirectory(Path.Combine(workDirectory, "softpaq"));
        var extractExit = await run.ExecAsync(file, InstallCommands.HpExtractArguments(extractDir), Path.GetDirectoryName(file), "Unpacking the HP SoftPaq").ConfigureAwait(false);
        if (!InstallExitCodes.IsHpExtractSuccess(extractExit, Directory.EnumerateFileSystemEntries(extractDir).Any()))
        {
            return Fail(run.Offer, extractExit, $"The HP SoftPaq could not be unpacked (exit code {extractExit.ToString(CultureInfo.InvariantCulture)}). Delete it and download it again.");
        }

        var program = CommandLine.Split(silentInstall)[0];
        if (InstallCommands.ResolveProgram(program, extractDir, File.Exists) is null)
        {
            return Fail(run.Offer, null, $"The SoftPaq's install program \"{program}\" was not found after unpacking it to {extractDir}. Install it manually from that folder.");
        }

        var exit = await run.ExecInstallerAsync(() => run.ExecBatchAsync(silentInstall, extractDir, workDirectory, "Running the HP installer"), "Running the HP installer").ConfigureAwait(false);
        return FromExitCode(run.Offer, exit, InstallExitCodes.Map(exit, run.Offer.Install.SuccessExitCodes, run.Offer.Install.RebootExitCodes));
    }

    private async Task<InstallResult> LenovoAsync(Run run, string file, string workDirectory)
    {
        var install = run.Offer.Install;
        if (string.IsNullOrWhiteSpace(install.Arguments))
        {
            return Fail(run.Offer, null, "Lenovo's catalog did not give an install command for this package, so it cannot be installed automatically.");
        }

        var downloadDir = Path.GetDirectoryName(file)!;
        var windowsDir = Path.GetDirectoryName(_systemDirectory) ?? @"C:\Windows";
        string packagePath;
        if (!string.IsNullOrWhiteSpace(install.ExtractCommand))
        {
            packagePath = FreshDirectory(Path.Combine(workDirectory, "package"));
            var extract = InstallCommands.SplitAndExpandLenovo(install.ExtractCommand, packagePath, windowsDir);
            var extractor = ResolveBeside(extract[0], file);
            var extractExit = await run.ExecAsync(extractor, [.. extract.Skip(1)], downloadDir, "Unpacking the Lenovo package").ConfigureAwait(false);
            if (extractExit != 0)
            {
                return Fail(run.Offer, extractExit, $"The Lenovo package could not be unpacked (exit code {extractExit.ToString(CultureInfo.InvariantCulture)}). Delete it and download it again.");
            }
        }
        else
        {
            // Nothing to unpack: the install command runs the downloaded file from where it was saved.
            packagePath = downloadDir;
        }

        var commandLine = InstallCommands.ExpandLenovoCommandLine(install.Arguments, packagePath, windowsDir);
        var exit = await run.ExecInstallerAsync(() => run.ExecBatchAsync(commandLine, packagePath, workDirectory, "Running the Lenovo installer"), "Running the Lenovo installer").ConfigureAwait(false);
        return FromExitCode(run.Offer, exit, InstallExitCodes.Map(exit, install.SuccessExitCodes, install.RebootExitCodes));
    }

    private async Task<InstallResult> InfCabAsync(Run run, string file, string workDirectory)
    {
        if (!string.Equals(Path.GetExtension(file), ".cab", StringComparison.OrdinalIgnoreCase))
        {
            return Fail(run.Offer, null, $"Expected a .cab driver package but got {Path.GetFileName(file)}. It was not installed.");
        }

        var extractDir = FreshDirectory(Path.Combine(workDirectory, "drivers"));
        var expandExit = await run.ExecAsync(Path.Combine(_systemDirectory, "expand.exe"), InstallCommands.ExpandArguments(file, extractDir), workDirectory, "Unpacking the driver").ConfigureAwait(false);
        if (expandExit != 0)
        {
            return Fail(run.Offer, expandExit, $"The driver package could not be unpacked (expand.exe exit code {expandExit.ToString(CultureInfo.InvariantCulture)}). Delete it and download it again.");
        }

        if (!Directory.EnumerateFiles(extractDir, "*.inf", SearchOption.AllDirectories).Any())
        {
            return Fail(run.Offer, null, "The driver package did not contain any driver (.inf) files. It was not installed.");
        }

        var exit = await run.ExecAsync(Path.Combine(_systemDirectory, "pnputil.exe"), InstallCommands.PnpUtilArguments(extractDir), workDirectory, "Installing the driver with pnputil").ConfigureAwait(false);
        var stage = InstallExitCodes.MapPnpUtil(exit);
        if (stage == InstallStage.Failed && (run.Offer.Install.SuccessExitCodes.Contains(exit) || run.Offer.Install.RebootExitCodes.Contains(exit)))
        {
            stage = InstallExitCodes.Map(exit, run.Offer.Install.SuccessExitCodes, run.Offer.Install.RebootExitCodes);
        }

        var hint = stage == InstallStage.Failed ? @"Details are in C:\Windows\INF\setupapi.dev.log." : null;
        return FromExitCode(run.Offer, exit, stage, hint);
    }

    private InstallResult OpenUrl(DriverOffer offer)
    {
        var url = offer.Install.Url ?? offer.DetailsUrl;
        if (url is null || !url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp))
        {
            return Fail(offer, null, "This update has no web page to open. Check the vendor's support site.");
        }

        return _openUrl(url)
            ? new InstallResult(offer, InstallStage.OpenedInBrowser, null, "Opened the vendor's page in your browser. Follow the steps there to install it.")
            : Fail(offer, null, $"Could not open your web browser. Visit {url} to install it.");
    }

    private InstallResult FromExitCode(DriverOffer offer, int exitCode, InstallStage stage, string? hint = null) =>
        new(offer, stage, exitCode, InstallExitCodes.Message(stage, exitCode, offer.Install.Method, hint));

    private static InstallResult Fail(DriverOffer offer, int? exitCode, string message) => new(offer, InstallStage.Failed, exitCode, message);

    /// <summary>
    /// The Lenovo extract command names the downloaded exe; it lives beside the downloaded file. Only a file in
    /// the download folder is ever run: a full path in the command (say, to a program already on the PC) is
    /// reduced to its file name, so nothing but the verified download can start.
    /// </summary>
    internal string ResolveBeside(string program, string downloadedFile)
    {
        var beside = Path.Combine(Path.GetDirectoryName(downloadedFile)!, Path.GetFileName(program));
        if (File.Exists(beside))
        {
            return beside;
        }

        _log.Warn($"The extract command names {program}, which was not found; using the downloaded file {Path.GetFileName(downloadedFile)} instead.");
        return downloadedFile;
    }

    private static string FreshDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

        Directory.CreateDirectory(path);
        return path;
    }

    private static string SystemDirectory()
    {
        // A 32-bit process on 64-bit Windows must use Sysnative to reach the real pnputil.exe.
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return !Environment.Is64BitProcess && Environment.Is64BitOperatingSystem
            ? Path.Combine(windows, "Sysnative")
            : Environment.SystemDirectory;
    }

    private static bool OpenInBrowser(Uri url)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static string Truncate(string text) =>
        text.Length <= MaxLoggedOutput ? text.Trim() : text[..MaxLoggedOutput].Trim() + " [...]";

    /// <summary>State for one install: shares the 45-minute budget across steps and logs every step.</summary>
    private sealed class Run(WindowsDriverInstaller owner, DriverOffer offer, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private int _scripts;

        public DriverOffer Offer => offer;

        /// <summary>
        /// Runs an installer, and runs it again (up to <see cref="MaxBusyRetries"/> times, within the time budget) while
        /// it exits with 1618 because another installation is in progress.
        /// </summary>
        public async Task<int> ExecInstallerAsync(Func<Task<int>> exec, string step)
        {
            var exit = await exec().ConfigureAwait(false);
            var listed = offer.Install.SuccessExitCodes.Contains(InstallExitCodes.InstallAlreadyRunning)
                || offer.Install.RebootExitCodes.Contains(InstallExitCodes.InstallAlreadyRunning);
            for (var retry = 1; !listed && exit == InstallExitCodes.InstallAlreadyRunning && retry <= MaxBusyRetries; retry++)
            {
                if (InstallTimeout - _elapsed.Elapsed <= BusyRetryDelay)
                {
                    break;
                }

                owner._log.Info($"{step}: another installation is in progress (exit code 1618); trying again in {BusyRetryDelay.TotalSeconds:0} seconds ({retry.ToString(CultureInfo.InvariantCulture)} of {MaxBusyRetries.ToString(CultureInfo.InvariantCulture)}).");
                progress?.Report(new InstallProgress(offer, InstallStage.Installing, null, "Waiting for another installation to finish"));
                await owner._delay(BusyRetryDelay, ct).ConfigureAwait(false);
                exit = await exec().ConfigureAwait(false);
            }

            return exit;
        }

        public async Task<int> ExecAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory, string step)
        {
            var remaining = InstallTimeout - _elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException();
            }

            progress?.Report(new InstallProgress(offer, InstallStage.Installing, null, step));
            owner._log.Info($"{step}: {CommandLine.Quote(fileName)} {CommandLine.Join(arguments)}");
            var result = await owner._runner.RunAsync(fileName, arguments, remaining, ct, workingDirectory).ConfigureAwait(false);
            var output = new StringBuilder();
            output.Append(CultureInfo.InvariantCulture, $"{step} finished with exit code {result.ExitCode}.");
            if (!string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                output.Append(" Output: ").Append(Truncate(result.StandardOutput));
            }

            if (!string.IsNullOrWhiteSpace(result.StandardError))
            {
                output.Append(" Errors: ").Append(Truncate(result.StandardError));
            }

            owner._log.Info(output.ToString());
            return result.ExitCode;
        }

        /// <summary>Runs a catalog command line through cmd.exe, from <paramref name="workingDirectory"/>.</summary>
        public async Task<int> ExecBatchAsync(string commandLine, string workingDirectory, string scriptDirectory, string step)
        {
            var script = Path.Combine(scriptDirectory, $"install-{++_scripts}.cmd");
            await File.WriteAllTextAsync(script, InstallCommands.BatchScript(commandLine, workingDirectory), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);
            owner._log.Info($"{step}: {commandLine} (from {workingDirectory})");
            return await ExecAsync(Path.Combine(owner._systemDirectory, "cmd.exe"), ["/d", "/c", script], workingDirectory, step).ConfigureAwait(false);
        }
    }
}
