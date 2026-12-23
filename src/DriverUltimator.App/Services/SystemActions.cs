using System.Diagnostics;
using System.Runtime.InteropServices;
using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.App.Services;

/// <summary>Small OS actions the app needs that Core does not cover.</summary>
internal static class SystemActions
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    /// <summary>True when the OS asks apps to cut down on animation.</summary>
    public static bool OsPrefersReducedMotion()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                return SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var enabled, 0) && !enabled;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }
        }

        return Environment.GetEnvironmentVariable("GTK_ENABLE_ANIMATIONS") == "0";
    }

    /// <summary>Asks the OS to restart now. Returns false if the command could not be started.</summary>
    public static bool RestartComputer(IAppLog log)
    {
        try
        {
            var start = OperatingSystem.IsWindows()
                ? new ProcessStartInfo("shutdown.exe", ["/r", "/t", "5", "/c", "Driver Ultimator is restarting your PC to finish installing drivers."])
                : new ProcessStartInfo("systemctl", ["reboot"]);
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            using var process = Process.Start(start);
            log.Info("Restart requested");
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            log.Error("Restart could not be started", ex);
            return false;
        }
    }

    /// <summary>Opens a folder in the system file manager.</summary>
    public static void OpenFolder(string path, IAppLog log)
    {
        try
        {
            var start = OperatingSystem.IsWindows()
                ? new ProcessStartInfo("explorer.exe", [path])
                : new ProcessStartInfo("xdg-open", [path]);
            start.UseShellExecute = false;
            using var _ = Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            log.Error($"Could not open {path}", ex);
        }
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);
}
