using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using Microsoft.Win32;

namespace DriverUltimator.Core.Platform.Windows;

/// <summary>
/// Reads the manufacturer, model, SKU and baseboard from WMI (SMBIOS), the Windows edition and build
/// from Win32_OperatingSystem, and the feature-update name (e.g. "22H2") from the registry.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSystemInfoProvider(IAppLog log) : ISystemInfoProvider
{
    private const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    public Task<SystemInfo> GetAsync(CancellationToken ct) => Task.Run(
        () =>
        {
            var computer = Wmi.QueryFirst("SELECT Manufacturer, Model, SystemSKUNumber FROM Win32_ComputerSystem", log, ct);
            var board = Wmi.QueryFirst("SELECT Product FROM Win32_BaseBoard", log, ct);
            var os = Wmi.QueryFirst("SELECT Caption, Version, BuildNumber FROM Win32_OperatingSystem", log, ct);

            string? displayVersion = null;
            string? releaseId = null;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(CurrentVersionKey);
                displayVersion = key?.GetValue("DisplayVersion") as string;
                releaseId = key?.GetValue("ReleaseId") as string;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                log.Warn($"Could not read the Windows version name from the registry: {ex.Message}");
            }

            var facts = new WindowsSystemFacts(
                Manufacturer: Wmi.String(computer, "Manufacturer"),
                Model: Wmi.String(computer, "Model"),
                SystemSku: Wmi.String(computer, "SystemSKUNumber"),
                BaseboardProduct: Wmi.String(board, "Product"),
                OsCaption: Wmi.String(os, "Caption"),
                OsVersion: Wmi.String(os, "Version"),
                BuildNumber: Wmi.String(os, "BuildNumber"),
                DisplayVersion: displayVersion,
                ReleaseId: releaseId,
                Architecture: RuntimeInformation.OSArchitecture);

            var info = SystemInfoMapper.Map(facts);
            log.Info($"System: {info.Manufacturer} {info.Model} (baseboard {info.BaseboardProduct}, SKU {info.SystemSku}), {info.OsName} {info.WindowsDisplayVersion} build {info.WindowsBuild}, {info.Architecture}");
            return info;
        },
        ct);
}

/// <summary>Small helpers around <see cref="ManagementObjectSearcher"/>.</summary>
[SupportedOSPlatform("windows")]
internal static class Wmi
{
    /// <summary>Runs a query and returns the first result, or null (logged) when WMI fails or finds nothing.</summary>
    public static ManagementBaseObject? QueryFirst(string query, IAppLog log, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var searcher = new ManagementObjectSearcher(query);
            using var results = searcher.Get();
            return results.Cast<ManagementBaseObject>().FirstOrDefault();
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            log.Warn($"WMI query failed ({query}): {ex.Message}");
            return null;
        }
    }

    /// <summary>Runs a query and maps every result. Throws a clear error if WMI is broken.</summary>
    public static List<T> Query<T>(string query, Func<ManagementBaseObject, T> map, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var searcher = new ManagementObjectSearcher(query);
            using var results = searcher.Get();
            var list = new List<T>();
            foreach (var item in results)
            {
                ct.ThrowIfCancellationRequested();
                using (item)
                {
                    list.Add(map(item));
                }
            }

            return list;
        }
        catch (Exception ex) when (ex is ManagementException or COMException)
        {
            throw new InvalidOperationException(
                $"Windows Management Instrumentation (WMI) did not answer ({ex.Message}). Restart your PC; if this keeps happening, run 'winmgmt /verifyrepository' in an administrator command prompt.",
                ex);
        }
    }

    public static string? String(ManagementBaseObject? obj, string property) => Value(obj, property) as string;

    public static string[] Strings(ManagementBaseObject? obj, string property) => Value(obj, property) as string[] ?? [];

    public static object? Value(ManagementBaseObject? obj, string property)
    {
        if (obj is null)
        {
            return null;
        }

        try
        {
            return obj[property];
        }
        catch (ManagementException)
        {
            // Property not present on this Windows version.
            return null;
        }
    }
}
