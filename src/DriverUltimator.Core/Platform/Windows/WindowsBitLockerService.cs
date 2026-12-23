using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.Core.Platform.Windows;

/// <summary>
/// BitLocker on the Windows drive (%SystemDrive%), through WMI root\CIMV2\Security\MicrosoftVolumeEncryption
/// Win32_EncryptableVolume, with manage-bde as the fallback. Both need administrator rights, which installs have.
/// Suspending uses DisableKeyProtectors with a restart count of 1, the same as Suspend-BitLocker -RebootCount 1:
/// Windows turns protection back on by itself after the next restart. Nothing here decrypts the drive, removes a
/// key protector or reads a recovery key, and raw manage-bde output is never logged.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsBitLockerService(IProcessRunner runner, IAppLog log) : IBitLockerService
{
    private const string Namespace = @"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption";
    private static readonly TimeSpan ManageBdeTimeout = TimeSpan.FromSeconds(60);

    public bool IsSupported => true;

    public async Task<BitLockerProtection> GetProtectionAsync(CancellationToken ct)
    {
        var drive = SystemDrive();
        var (wmi, missing) = await Task.Run(() => ReadWithWmi(drive, ct), ct).ConfigureAwait(false);
        if (wmi is { } known)
        {
            return known;
        }

        var manageBde = ManageBdePath();
        if (!File.Exists(manageBde))
        {
            // No WMI provider and no manage-bde: this Windows has no BitLocker at all.
            log.Info(missing ? $"BitLocker is not part of this Windows; {drive} is not encrypted" : "BitLocker status is unknown: manage-bde was not found");
            return missing ? BitLockerProtection.Off : BitLockerProtection.Unknown;
        }

        try
        {
            var result = await runner.RunAsync(manageBde, ["-status", drive], ManageBdeTimeout, ct).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                log.Warn($"BitLocker status is unknown: manage-bde -status {drive} exited with 0x{result.ExitCode.ToString("X8", CultureInfo.InvariantCulture)} (it needs administrator rights)");
                return BitLockerProtection.Unknown;
            }

            var parsed = ManageBdeOutput.ParseProtection(result.StandardOutput);
            log.Info($"BitLocker on {drive} (from manage-bde): {parsed}");
            return parsed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Error($"BitLocker status is unknown: manage-bde -status {drive} could not run", ex);
            return BitLockerProtection.Unknown;
        }
    }

    public async Task<bool> SuspendForOneRestartAsync(CancellationToken ct)
    {
        var drive = SystemDrive();
        var suspended = await Task.Run(() => SuspendWithWmi(drive, ct), ct).ConfigureAwait(false);
        if (!suspended)
        {
            suspended = await SuspendWithManageBdeAsync(drive, ct).ConfigureAwait(false);
        }

        if (!suspended)
        {
            return false;
        }

        // A suspended volume reports protection off. If it still reads on, the suspend did not take.
        if (await GetProtectionAsync(ct).ConfigureAwait(false) == BitLockerProtection.On)
        {
            log.Warn($"BitLocker on {drive} still reports protection on after it was paused");
            return false;
        }

        log.Info($"BitLocker on {drive} is paused until the next restart; Windows turns it back on after that restart");
        return true;
    }

    /// <summary>The status from WMI, or null when WMI could not say; <c>missing</c> is true when the provider does not exist.</summary>
    private (BitLockerProtection? Status, bool Missing) ReadWithWmi(string drive, CancellationToken ct)
    {
        try
        {
            using var volume = FindVolume(drive, ct);
            if (volume is null)
            {
                log.Info($"BitLocker: {drive} is not an encryptable volume, so it is not protected");
                return (BitLockerProtection.Off, false);
            }

            using var output = volume.InvokeMethod("GetProtectionStatus", null, null);
            var returnValue = Convert.ToUInt32(output["ReturnValue"], CultureInfo.InvariantCulture);
            if (returnValue != 0)
            {
                log.Warn($"BitLocker: GetProtectionStatus on {drive} returned 0x{returnValue.ToString("X8", CultureInfo.InvariantCulture)}");
                return (null, false);
            }

            // 0 = unprotected (or suspended), 1 = protected, 2 = unknown (the volume is locked).
            var status = Convert.ToUInt32(output["ProtectionStatus"], CultureInfo.InvariantCulture) switch
            {
                0 => BitLockerProtection.Off,
                1 => BitLockerProtection.On,
                _ => BitLockerProtection.Unknown,
            };
            log.Info($"BitLocker on {drive} (from WMI): {status}");
            return (status, false);
        }
        catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass)
        {
            log.Info("BitLocker: the Win32_EncryptableVolume WMI provider is not on this PC; trying manage-bde");
            return (null, true);
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            log.Warn($"BitLocker: WMI could not read the status of {drive} ({ex.Message.Trim()}); trying manage-bde");
            return (null, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Error($"BitLocker: WMI could not read the status of {drive}; trying manage-bde", ex);
            return (null, false);
        }
    }

    private bool SuspendWithWmi(string drive, CancellationToken ct)
    {
        try
        {
            using var volume = FindVolume(drive, ct);
            if (volume is null)
            {
                log.Warn($"BitLocker: {drive} was not found as an encryptable volume, so it could not be paused through WMI");
                return false;
            }

            using var input = volume.GetMethodParameters("DisableKeyProtectors");
            input["DisableCount"] = 1u;
            ct.ThrowIfCancellationRequested();
            using var output = volume.InvokeMethod("DisableKeyProtectors", input, null);
            var returnValue = Convert.ToUInt32(output["ReturnValue"], CultureInfo.InvariantCulture);
            if (returnValue != 0)
            {
                log.Warn($"BitLocker: DisableKeyProtectors(1) on {drive} returned 0x{returnValue.ToString("X8", CultureInfo.InvariantCulture)}; trying manage-bde");
                return false;
            }

            log.Info($"BitLocker: DisableKeyProtectors(1) on {drive} succeeded");
            return true;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            log.Warn($"BitLocker: WMI could not pause {drive} ({ex.Message.Trim()}); trying manage-bde");
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Error($"BitLocker: WMI could not pause {drive}; trying manage-bde", ex);
            return false;
        }
    }

    private async Task<bool> SuspendWithManageBdeAsync(string drive, CancellationToken ct)
    {
        var manageBde = ManageBdePath();
        if (!File.Exists(manageBde))
        {
            log.Warn("BitLocker could not be paused: manage-bde was not found");
            return false;
        }

        try
        {
            var result = await runner.RunAsync(manageBde, ["-protectors", "-disable", drive, "-RebootCount", "1"], ManageBdeTimeout, ct).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                log.Warn($"BitLocker could not be paused: manage-bde -protectors -disable {drive} -RebootCount 1 exited with 0x{result.ExitCode.ToString("X8", CultureInfo.InvariantCulture)}");
                return false;
            }

            log.Info($"BitLocker: manage-bde -protectors -disable {drive} -RebootCount 1 succeeded");
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Error($"BitLocker could not be paused: manage-bde -protectors -disable {drive} could not run", ex);
            return false;
        }
    }

    private static ManagementObject? FindVolume(string drive, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // The drive letter is checked to be "X:" before it gets here, so it is safe inside the query.
        using var searcher = new ManagementObjectSearcher(Namespace, $"SELECT * FROM Win32_EncryptableVolume WHERE DriveLetter = '{drive}'");
        using var results = searcher.Get();
        ManagementObject? found = null;
        foreach (var item in results)
        {
            if (found is null && item is ManagementObject volume)
            {
                found = volume;
            }
            else
            {
                item.Dispose();
            }
        }

        return found;
    }

    private static string ManageBdePath() => Path.Combine(Environment.SystemDirectory, "manage-bde.exe");

    /// <summary>The Windows drive as "C:".</summary>
    internal static string SystemDrive()
    {
        var drive = Environment.GetEnvironmentVariable("SystemDrive");
        if (drive is null || !ManageBdeOutput.IsDriveLetter(drive))
        {
            drive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
        }

        return drive is not null && ManageBdeOutput.IsDriveLetter(drive) ? drive.ToUpperInvariant() : "C:";
    }
}

/// <summary>Reads manage-bde output. Pure. Only English output is understood; anything else is unknown.</summary>
internal static partial class ManageBdeOutput
{
    public static BitLockerProtection ParseProtection(string? output)
    {
        var match = ProtectionRegex().Match(output ?? string.Empty);
        if (!match.Success)
        {
            return BitLockerProtection.Unknown;
        }

        // A suspended volume reads "Protection Off", sometimes followed by the restarts left.
        return match.Groups[1].Value.Equals("On", StringComparison.OrdinalIgnoreCase) ? BitLockerProtection.On : BitLockerProtection.Off;
    }

    public static bool IsDriveLetter(string text) => DriveRegex().IsMatch(text);

    [GeneratedRegex(@"^\s*Protection Status:\s*Protection (On|Off)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProtectionRegex();

    [GeneratedRegex(@"^[A-Za-z]:$", RegexOptions.CultureInvariant)]
    private static partial Regex DriveRegex();
}
