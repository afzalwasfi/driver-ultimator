using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Windows;

/// <summary>Builds the argument lists and command lines for each install method. Pure, so it is unit-tested.</summary>
internal static partial class InstallCommands
{
    /// <summary>Windows programs a catalog install command may name without a path.</summary>
    private static readonly HashSet<string> SystemPrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "cmd.exe", "msiexec", "msiexec.exe", "powershell", "powershell.exe", "pnputil", "pnputil.exe",
        "rundll32", "rundll32.exe", "wscript", "wscript.exe", "cscript", "cscript.exe", "reg", "reg.exe",
    };

    /// <summary>
    /// HP SoftPaq extraction: -e extract only, -s silent (no prompts), -f the target folder. HP's SoftPaq FAQ
    /// documents -s and -f (written "-f&lt;path&gt;"); -e is the widely used extract-only switch for SoftPaqs but no
    /// HP document defines it. The folder is passed as its own argument so a path with spaces is quoted.
    /// </summary>
    public static IReadOnlyList<string> HpExtractArguments(string extractDirectory) => ["-e", "-s", "-f", extractDirectory];

    /// <summary>Dell Update Package: /s silent, /l= log file (quoted by the process layer when the path has spaces).</summary>
    public static IReadOnlyList<string> DellArguments(string workDirectory) => ["/s", "/l=" + Path.Combine(workDirectory, "dell.log")];

    /// <summary>
    /// NVIDIA display driver package: -s silent, -noreboot no automatic restart, -noeula skip the licence screen.
    /// NVIDIA documents only -s (and -n); -noreboot and -noeula are the switches in common administrative use.
    /// A catalog that supplies its own arguments overrides these.
    /// </summary>
    public static IReadOnlyList<string> NvidiaArguments(string? catalogArguments) =>
        string.IsNullOrWhiteSpace(catalogArguments) ? ["-s", "-noreboot", "-noeula"] : CommandLine.Split(catalogArguments, firstIsProgram: false);

    /// <summary>expand.exe "&lt;cab&gt;" -F:* "&lt;dir&gt;": unpack every file in the cab.</summary>
    public static IReadOnlyList<string> ExpandArguments(string cabFile, string extractDirectory) => [cabFile, "-F:*", extractDirectory];

    /// <summary>pnputil /add-driver "&lt;dir&gt;\*.inf" /subdirs /install: stage every INF and install it on matching devices.</summary>
    public static IReadOnlyList<string> PnpUtilArguments(string extractDirectory) =>
        ["/add-driver", Path.Combine(extractDirectory, "*.inf"), "/subdirs", "/install"];

    /// <summary>
    /// Replaces Lenovo's %PACKAGEPATH% (case-insensitive) with <paramref name="packagePath"/>. When the catalog
    /// glued a file name straight onto the placeholder ("%PACKAGEPATH%setup.exe") a separator is added.
    /// %WINDOWS% becomes the Windows folder.
    /// </summary>
    public static string ExpandLenovoPlaceholders(string template, string packagePath, string windowsDirectory)
    {
        var dir = packagePath.TrimEnd('\\', '/');
        var expanded = PackagePathRegex().Replace(template, m =>
        {
            var next = m.Index + m.Length < template.Length ? template[m.Index + m.Length] : '\0';
            return char.IsLetterOrDigit(next) || next is '_' or '-' ? dir + "\\" : dir;
        });
        return WindowsRegex().Replace(expanded, windowsDirectory.TrimEnd('\\').Replace("$", "$$", StringComparison.Ordinal));
    }

    /// <summary>
    /// Splits a Lenovo command line (such as an ExtractCommand) into arguments first and only then expands the
    /// placeholders in each one, so a package path containing spaces stays a single argument.
    /// </summary>
    public static IReadOnlyList<string> SplitAndExpandLenovo(string template, string packagePath, string windowsDirectory) =>
        [.. CommandLine.Split(template).Select(token => ExpandLenovoPlaceholders(token, packagePath, windowsDirectory))];

    /// <summary>
    /// Expands placeholders in a Lenovo command line that cmd.exe will run. A whitespace-separated token that
    /// contains a placeholder and no quotes of its own is quoted when the expanded path would break it apart
    /// (spaces or cmd.exe special characters), so "%PACKAGEPATH%\setup.exe -s" works from "C:\Users\Jo Smith".
    /// </summary>
    public static string ExpandLenovoCommandLine(string template, string packagePath, string windowsDirectory)
    {
        var sb = new StringBuilder();
        var i = 0;
        while (i < template.Length)
        {
            if (char.IsWhiteSpace(template[i]))
            {
                sb.Append(template[i++]);
                continue;
            }

            var start = i;
            var quoted = false;
            while (i < template.Length && (quoted || !char.IsWhiteSpace(template[i])))
            {
                if (template[i] == '"')
                {
                    quoted = !quoted;
                }

                i++;
            }

            var token = template[start..i];
            var expanded = ExpandLenovoPlaceholders(token, packagePath, windowsDirectory);
            var needsQuotes = !token.Contains('"', StringComparison.Ordinal)
                && ((PackagePathRegex().IsMatch(token) && BreaksCmdToken(packagePath))
                    || (WindowsRegex().IsMatch(token) && BreaksCmdToken(windowsDirectory)));
            sb.Append(needsQuotes ? "\"" + expanded + "\"" : expanded);
        }

        return sb.ToString();
    }

    private static bool BreaksCmdToken(string path) => path.IndexOfAny([' ', '\t', '&', '(', ')', '^', '|', '<', '>', ',', ';', '=']) >= 0;

    /// <summary>
    /// Finds the program a catalog command line starts with. Relative names are looked up in
    /// <paramref name="baseDirectory"/>; well-known Windows programs (cmd, msiexec, ...) are allowed as they are.
    /// Returns null when the program cannot be found.
    /// </summary>
    public static string? ResolveProgram(string program, string baseDirectory, Func<string, bool> fileExists)
    {
        if (string.IsNullOrWhiteSpace(program))
        {
            return null;
        }

        if (Path.IsPathRooted(program))
        {
            return fileExists(program) ? program : null;
        }

        var local = Path.GetFullPath(Path.Combine(baseDirectory, program));
        if (fileExists(local))
        {
            return local;
        }

        return SystemPrograms.Contains(program) ? program : null;
    }

    /// <summary>
    /// A batch file that runs <paramref name="commandLine"/> exactly as written, from <paramref name="workingDirectory"/>,
    /// and passes its exit code back. Running catalog command lines through a batch file keeps cmd.exe's own quoting
    /// rules intact ("cmd /c" with nested quotes cannot be expressed through an argument list).
    /// </summary>
    public static string BatchScript(string commandLine, string workingDirectory)
    {
        var sb = new StringBuilder();
        sb.Append("@echo off\r\n");
        sb.Append("chcp 65001 >nul\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"cd /d \"{workingDirectory}\"\r\n");
        sb.Append("call ").Append(commandLine.Trim()).Append("\r\n");
        sb.Append("exit /b %ERRORLEVEL%\r\n");
        return sb.ToString();
    }

    [GeneratedRegex("%PACKAGEPATH%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PackagePathRegex();

    [GeneratedRegex("%WINDOWS%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsRegex();
}

/// <summary>Maps installer exit codes to an outcome and a plain-English message. Pure.</summary>
internal static class InstallExitCodes
{
    /// <summary>pnputil: ERROR_NO_MORE_ITEMS, no device took the driver (none matches, or it already has the same or a better one).</summary>
    public const int PnpUtilNothingInstalled = 259;

    public const int RebootRequired = 3010;
    public const int RebootInitiated = 1641;

    /// <summary>ERROR_INSTALL_ALREADY_RUNNING: Windows Installer is busy with another installation; nothing was changed.</summary>
    public const int InstallAlreadyRunning = 1618;

    /// <summary>
    /// ERROR_NOT_FOUND. HP SoftPaqs return it after a successful extract-only run (-e), because no
    /// install step ran. Seen on real SoftPaqs (e.g. sp142678): files unpacked, exit code 1168.
    /// </summary>
    public const int HpExtractOnlyDone = 1168;

    /// <summary>
    /// Whether an HP SoftPaq extract worked. The files on disk are the real signal: HP's
    /// extractor returns 0 or 1168 on success, and anything else with files present is suspect.
    /// </summary>
    public static bool IsHpExtractSuccess(int exitCode, bool filesExtracted) =>
        filesExtracted && exitCode is 0 or HpExtractOnlyDone;

    /// <summary>NVIDIA setup: success, but the PC must restart (NVIDIA's driver installation guide: "1: Success, but reboot required").</summary>
    public const int NvidiaRebootRequired = 1;

    /// <summary>Dell Update Package REBOOT_REQUIRED.</summary>
    public const int DellRebootRequired = 2;

    /// <summary>Dell Update Package REBOOTING_SYSTEM: the update worked and the package is restarting the PC.</summary>
    public const int DellRebooting = 6;

    /// <summary>
    /// Reboot codes win over success codes; 0 is always success. 3010 (ERROR_SUCCESS_REBOOT_REQUIRED) and
    /// 1641 (ERROR_SUCCESS_REBOOT_INITIATED) are Windows' standard "installed, restart needed" results, so
    /// they count as such for every installer even when the catalog lists only its own codes.
    /// </summary>
    public static InstallStage Map(int exitCode, IReadOnlyList<int> successCodes, IReadOnlyList<int> rebootCodes)
    {
        if (exitCode is RebootRequired or RebootInitiated || rebootCodes.Contains(exitCode))
        {
            return InstallStage.SucceededRebootRequired;
        }

        return exitCode == 0 || successCodes.Contains(exitCode) ? InstallStage.Succeeded : InstallStage.Failed;
    }

    /// <summary>
    /// Dell Update Package (Dell's DUP CLI exit codes): 0 success, 2 restart needed, 6 the package is restarting
    /// the PC, anything else failure.
    /// </summary>
    public static InstallStage MapDell(int exitCode, InstallSpec spec) =>
        Map(exitCode, [0, .. spec.SuccessExitCodes], [DellRebootRequired, DellRebooting, .. spec.RebootExitCodes.Where(c => c != 0)]);

    /// <summary>NVIDIA setup: 0 success, 1 success with a restart needed, anything else failure.</summary>
    public static InstallStage MapNvidia(int exitCode, InstallSpec spec) =>
        Map(exitCode, spec.SuccessExitCodes, [NvidiaRebootRequired, .. spec.RebootExitCodes.Where(c => c != 0)]);

    /// <summary>
    /// pnputil (Microsoft's documented return values): 0 installed; 3010 installed, restart needed; 1641 installed
    /// and restarting; 259 the driver was added to the driver store but no device took it, which is reported
    /// as <see cref="InstallStage.Skipped"/> because nothing on the PC changed.
    /// </summary>
    public static InstallStage MapPnpUtil(int exitCode) => exitCode switch
    {
        0 => InstallStage.Succeeded,
        RebootRequired or RebootInitiated => InstallStage.SucceededRebootRequired,
        PnpUtilNothingInstalled => InstallStage.Skipped,
        _ => InstallStage.Failed,
    };

    public static string Message(InstallStage stage, int exitCode, InstallMethod method, string? logHint = null) => stage switch
    {
        InstallStage.Succeeded => "Installed.",
        InstallStage.SucceededRebootRequired when exitCode == RebootInitiated || (method == InstallMethod.DellUpdatePackage && exitCode == DellRebooting) =>
            "Installed. The installer has started restarting your PC to finish.",
        InstallStage.SucceededRebootRequired => "Installed. Restart your PC to finish.",
        InstallStage.Skipped when method == InstallMethod.InfCab =>
            "Windows added the driver but no device took it: either none matches it or the device already has the same or a newer driver. Nothing was changed.",
        _ => Failure(exitCode, method, logHint),
    };

    private static string Failure(int exitCode, InstallMethod method, string? logHint)
    {
        var code = exitCode.ToString(CultureInfo.InvariantCulture);
        var reason = (method, exitCode) switch
        {
            (InstallMethod.DellUpdatePackage, 1) => "The Dell update failed.",
            (InstallMethod.DellUpdatePackage, 3) => "Dell says this version is already installed or is older than the installed one.",
            (InstallMethod.DellUpdatePackage, 4) => "A prerequisite for this Dell update is missing. Install the other updates first, then try again.",
            (InstallMethod.DellUpdatePackage, 5) => "Dell says this update does not apply to this PC or this version of Windows.",
            (InstallMethod.DellUpdatePackage, 7) => "This Dell update needs the BIOS password. Install it from Dell's own tool instead.",
            (_, 5) => "Access was denied. Run Driver Ultimator as administrator and try again.",
            (_, 740) => "The installer needs administrator rights. Run Driver Ultimator as administrator and try again.",
            (_, 1223) or (_, 1602) => "The installation was cancelled.",
            (_, 1603) => "The installer hit a fatal error.",
            (_, 1618) => "Another installation is already running. Wait for it to finish, then try again.",
            (_, 1638) => "Another version of this product is already installed.",
            _ => "The installer reported a failure.",
        };

        var hint = logHint is null ? string.Empty : " " + logHint;
        return $"{reason} (exit code {code}){hint}";
    }
}
