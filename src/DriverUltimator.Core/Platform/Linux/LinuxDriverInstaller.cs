using System.ComponentModel;
using System.Globalization;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Linux;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>
/// Installs Linux offers by running their command as root: through pkexec (which asks for the
/// administrator password) or directly when the app already runs as root.
/// </summary>
public sealed class LinuxDriverInstaller : IDriverInstaller
{
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan OpenUrlTimeout = TimeSpan.FromSeconds(30);

    private readonly IProcessRunner _runner;
    private readonly IAppLog _log;
    private readonly ILinuxFileSystem _fs;
    private readonly ToolLocator _tools;
    private readonly Func<bool> _isRoot;

    /// <param name="runner">Runs pkexec and the install commands.</param>
    /// <param name="log">Receives the command output.</param>
    /// <param name="rootPath">Root of the file tree (for pkexec and /var/run/reboot-required); "/" on a real system.</param>
    public LinuxDriverInstaller(IProcessRunner runner, IAppLog log, string rootPath = "/")
        : this(runner, log, new RootedFileSystem(rootPath), null, RootCheck.IsRoot)
    {
    }

    internal LinuxDriverInstaller(IProcessRunner runner, IAppLog log, ILinuxFileSystem fs, ToolLocator? tools, Func<bool> isRoot)
    {
        _runner = runner;
        _log = log;
        _fs = fs;
        _tools = tools ?? ToolLocator.ForRoot(fs);
        _isRoot = isRoot;
    }

    public async Task<InstallResult> InstallAsync(DriverOffer offer, string? downloadedFile, string workDirectory, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        return offer.Install.Method switch
        {
            InstallMethod.LinuxCommand => await RunCommandAsync(offer, progress, ct).ConfigureAwait(false),
            InstallMethod.OpenUrl => await OpenUrlAsync(offer, ct).ConfigureAwait(false),
            _ => Fail(offer, null, $"'{offer.Title}' is a {offer.Install.Method} package, which is for Windows and cannot be installed on Linux."),
        };
    }

    /// <summary>True when the offer changes the kernel, so the new version only runs after a restart.</summary>
    internal static bool IsKernelOffer(DriverOffer offer) =>
        offer.Category == DriverPackageMatcher.KernelCategory
        || (offer.Install.Command.Count > 1 && DriverPackageMatcher.IsKernelPackage(offer.Install.Command[^1]));

    /// <summary>
    /// CPU microcode is loaded at boot, so a new version only applies after a restart. Fedora, Arch and
    /// openSUSE leave no reboot-required file behind, so this is decided from the offer: a microcode
    /// package, or a package-manager batch (Arch's full update) that says it may need a restart.
    /// </summary>
    internal static bool NeedsRestartForMicrocode(DriverOffer offer) =>
        (offer.Install.Command.Count > 1 && DriverPackageMatcher.IsMicrocodePackage(offer.Install.Command[^1]))
        || (offer.SourceId == PackageManagerSource.SourceId && offer.MayRequireReboot);

    private async Task<InstallResult> RunCommandAsync(DriverOffer offer, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        if (offer.Install.Command.Count == 0)
        {
            return Fail(offer, null, $"'{offer.Title}' has no install command, so it cannot be installed.");
        }

        var isRoot = _isRoot();
        var command = PrivilegedCommand.Build(offer.Install.Command, isRoot, _tools);
        if (command is null)
        {
            return Fail(offer, null, "Installing needs administrator rights, but pkexec (polkit) is not installed. Install polkit, or run Driver Ultimator as root.");
        }

        var waiting = isRoot ? "Installing" : "Waiting for the administrator password";
        if (offer.IsFirmware)
        {
            // fwupdmgr -y answers its own "have your recovery key" question, so say it here. Never blocks the update.
            var encryption = await DiskEncryption.DetectAsync(_runner, _fs, _tools, ct).ConfigureAwait(false);
            if (encryption.Encrypted)
            {
                _log.Warn(encryption.TpmUnlock
                    ? "Disk encryption is on and unlocks with the TPM; after a firmware update it may ask for the recovery key."
                    : "Disk encryption is on; have the passphrase or recovery key ready before the firmware update.");
                waiting = DiskEncryption.Warning + " " + waiting;
            }
        }

        progress?.Report(new InstallProgress(offer, InstallStage.Installing, null, waiting));
        _log.Info($"Running: {command}");

        ProcessResult result;
        try
        {
            result = await _runner.RunAsync(command.FileName, command.Arguments, InstallTimeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return Fail(offer, null, $"The install did not finish within {InstallTimeout.TotalMinutes:0} minutes and was stopped.");
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            return Fail(offer, null, $"Could not start '{command.FileName}': {ex.Message}");
        }

        LogOutput(result);
        var code = result.ExitCode;

        // 126 and 127 are pkexec's only when pkexec says so; otherwise they are the install command's own.
        var pkexecRefused = !isRoot && code is PrivilegedCommand.PkexecDismissed or PrivilegedCommand.PkexecNotAuthorized
            && result.StandardError.Contains(PrivilegedCommand.PkexecRefusalPrefix, StringComparison.Ordinal);
        if (pkexecRefused && result.StandardError.Contains(PrivilegedCommand.PkexecNoAgent, StringComparison.Ordinal))
        {
            return Fail(offer, code, "No password prompt could be shown because no polkit authentication agent is running in this session, so nothing was installed. "
                + "Start one (desktops such as GNOME and KDE run one; on other desktops install and start polkit-gnome, lxpolkit or similar), or run Driver Ultimator as root.");
        }

        if (pkexecRefused && code == PrivilegedCommand.PkexecDismissed)
        {
            return Fail(offer, code, "The administrator password prompt was closed, so nothing was installed.");
        }

        if (pkexecRefused)
        {
            return Fail(offer, code, "Administrator permission was not granted (the password was wrong or your account may not install system software), so nothing was installed.");
        }

        var rebootByCode = code != 0 && offer.Install.RebootExitCodes.Contains(code);
        if (code != 0 && !rebootByCode && !offer.Install.SuccessExitCodes.Contains(code))
        {
            var tool = Path.GetFileName(offer.Install.Command[0]);
            return Fail(offer, code, $"{tool} failed with exit code {code.ToString(CultureInfo.InvariantCulture)}. {LastLines(result)}".TrimEnd());
        }

        var reboot = rebootByCode || offer.IsFirmware || IsKernelOffer(offer) || NeedsRestartForMicrocode(offer) || RebootPending();
        return new InstallResult(
            offer,
            reboot ? InstallStage.SucceededRebootRequired : InstallStage.Succeeded,
            code,
            reboot ? "Installed. Restart the computer to finish." : "Installed.");
    }

    private async Task<InstallResult> OpenUrlAsync(DriverOffer offer, CancellationToken ct)
    {
        if (offer.Install.Url is null)
        {
            return Fail(offer, null, $"'{offer.Title}' has no web page to open.");
        }

        try
        {
            var result = await _runner.RunAsync(_tools.Find("xdg-open") ?? "xdg-open", [offer.Install.Url.AbsoluteUri], OpenUrlTimeout, ct).ConfigureAwait(false);
            return result.ExitCode == 0
                ? new InstallResult(offer, InstallStage.OpenedInBrowser, 0, $"Opened {offer.Install.Url.AbsoluteUri} in your browser.")
                : Fail(offer, result.ExitCode, $"Could not open {offer.Install.Url.AbsoluteUri} (xdg-open exit code {result.ExitCode.ToString(CultureInfo.InvariantCulture)}). Open it in your browser yourself.");
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or TimeoutException)
        {
            return Fail(offer, null, $"Could not open {offer.Install.Url.AbsoluteUri} because xdg-open is not available. Open it in your browser yourself.");
        }
    }

    /// <summary>Debian and Ubuntu packages leave this file behind when they need a restart.</summary>
    private bool RebootPending() => _fs.FileExists("/var/run/reboot-required") || _fs.FileExists("/run/reboot-required");

    private void LogOutput(ProcessResult result)
    {
        _log.Info($"Exit code {result.ExitCode.ToString(CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            _log.Info(result.StandardOutput.TrimEnd());
        }

        if (!string.IsNullOrWhiteSpace(result.StandardError))
        {
            _log.Warn(result.StandardError.TrimEnd());
        }
    }

    private static string LastLines(ProcessResult result)
    {
        var text = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
        var lines = ProcessRunnerExtensions.SplitLines(text).Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(3);
        return string.Join(' ', lines);
    }

    private InstallResult Fail(DriverOffer offer, int? exitCode, string message)
    {
        _log.Warn($"{offer.Title}: {message}");
        return new InstallResult(offer, InstallStage.Failed, exitCode, message);
    }
}
