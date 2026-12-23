using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Principal;
using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.Core.Platform.Windows;

/// <summary>
/// Tells whether the app runs as administrator (needed to install drivers) and restarts it elevated through
/// the Windows UAC prompt.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsElevation(IAppLog log) : IElevation
{
    /// <summary>ERROR_CANCELLED: the user said no at the UAC prompt.</summary>
    private const int ErrorCancelled = 1223;

    public bool IsElevated => IsProcessElevated();

    public bool CanInstall => IsElevated;

    public bool TryRelaunchElevated(IReadOnlyList<string> arguments)
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(processPath))
        {
            log.Warn("Could not restart as administrator because the app's own path is unknown. Right-click Driver Ultimator and choose 'Run as administrator'.");
            return false;
        }

        var (fileName, commandLine) = RelaunchCommand.Build(processPath, EntryAssemblyPath(), arguments);
        var start = new ProcessStartInfo(fileName)
        {
            UseShellExecute = true,
            Verb = "runas",
            Arguments = commandLine,
            WorkingDirectory = Environment.CurrentDirectory,
        };

        try
        {
            using var process = Process.Start(start);
            log.Info("Restarted Driver Ultimator as administrator.");
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            log.Info("Restart as administrator was declined at the Windows prompt.");
            return false;
        }
        catch (Win32Exception ex)
        {
            log.Error("Could not restart as administrator. Right-click Driver Ultimator and choose 'Run as administrator'.", ex);
            return false;
        }
    }

    /// <summary>
    /// The app's .dll when it runs under the "dotnet" host during development; null in a published
    /// single-file app, where Assembly.Location is empty and the exe itself is relaunched.
    /// </summary>
    private static string? EntryAssemblyPath()
    {
        var name = Assembly.GetEntryAssembly()?.GetName().Name;
        if (name is null)
        {
            return null;
        }

        var dll = Path.Combine(AppContext.BaseDirectory, name + ".dll");
        return File.Exists(dll) ? dll : null;
    }

    /// <summary>True when this process has an elevated administrator token.</summary>
    internal static bool IsProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

/// <summary>Builds the command used to restart the app elevated. Pure.</summary>
internal static class RelaunchCommand
{
    /// <summary>
    /// The program and quoted command line to relaunch with. When running under the "dotnet" host
    /// (development), the app's .dll is passed first so the same app starts.
    /// </summary>
    public static (string FileName, string Arguments) Build(string processPath, string? entryAssemblyPath, IReadOnlyList<string> arguments)
    {
        var isDotnetHost = string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase);
        IEnumerable<string> all = isDotnetHost && !string.IsNullOrEmpty(entryAssemblyPath) ? [entryAssemblyPath, .. arguments] : arguments;
        return (processPath, CommandLine.Join(all));
    }
}
