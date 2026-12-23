using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.Core.Platform.Windows;

/// <summary>
/// Creates a System Restore point (type DEVICE_DRIVER_INSTALL) before drivers are installed, through WMI
/// root\default:SystemRestore.CreateRestorePoint. Returns false with a logged reason when not running as
/// administrator, when System Protection is off, or when Windows' once-per-24-hours limit skips it.
/// Never changes Windows settings.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRestorePointService(IAppLog log) : IRestorePointService
{
    private const uint DeviceDriverInstall = 10;
    private const uint BeginSystemChange = 100;

    public bool IsSupported => true;

    public Task<bool> CreateAsync(string description, CancellationToken ct) => Task.Run(
        () =>
        {
            if (!WindowsElevation.IsProcessElevated())
            {
                log.Warn(RestorePointMessages.NotElevated);
                return false;
            }

            try
            {
                var before = Latest(ct);
                uint returnValue;
                using (var systemRestore = new ManagementClass(@"\\.\root\default", "SystemRestore", null))
                using (var input = systemRestore.GetMethodParameters("CreateRestorePoint"))
                {
                    input["Description"] = description;
                    input["RestorePointType"] = DeviceDriverInstall;
                    input["EventType"] = BeginSystemChange;
                    ct.ThrowIfCancellationRequested();
                    using var output = systemRestore.InvokeMethod("CreateRestorePoint", input, null);
                    returnValue = Convert.ToUInt32(output["ReturnValue"], CultureInfo.InvariantCulture);
                }

                if (returnValue != 0)
                {
                    log.Warn(RestorePointMessages.ForReturnValue(returnValue));
                    return false;
                }

                // Windows returns success even when the 24-hour limit made it skip the restore point,
                // so check that a new one really exists.
                var after = Latest(ct);
                if (after is null || (before is not null && after.Sequence <= before.Sequence))
                {
                    log.Warn(RestorePointMessages.Skipped(before?.Created));
                    return false;
                }

                log.Info($"Restore point {after.Sequence.ToString(CultureInfo.InvariantCulture)} created: {description}");
                return true;
            }
            catch (ManagementException ex)
            {
                log.Warn(RestorePointMessages.ForManagementStatus(ex.ErrorCode, ex.Message));
                return false;
            }
            catch (COMException ex)
            {
                log.Warn(RestorePointMessages.ForReturnValue(unchecked((uint)ex.HResult)));
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                log.Warn(RestorePointMessages.NotElevated);
                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Anything else (WMI not usable on this PC, unexpected data) still only means "no restore point":
                // the caller goes on installing, so it must never see an exception from here.
                log.Error(RestorePointMessages.Unexpected, ex);
                return false;
            }
        },
        ct);

    private static RestorePointEntry? Latest(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var searcher = new ManagementObjectSearcher(@"root\default", "SELECT SequenceNumber, CreationTime FROM SystemRestore");
        using var results = searcher.Get();
        RestorePointEntry? latest = null;
        foreach (var item in results)
        {
            using (item)
            {
                var sequence = Convert.ToUInt32(item["SequenceNumber"], CultureInfo.InvariantCulture);
                if (latest is null || sequence > latest.Sequence)
                {
                    latest = new RestorePointEntry(sequence, RestorePointMessages.ParseCreationTime(item["CreationTime"] as string));
                }
            }
        }

        return latest;
    }

    private sealed record RestorePointEntry(uint Sequence, DateTime? Created);
}

/// <summary>Plain-English reasons a restore point was not created. Pure.</summary>
[SupportedOSPlatform("windows")]
internal static class RestorePointMessages
{
    public const string NotElevated =
        "No restore point was created because Driver Ultimator is not running as administrator. Restart it as administrator to get one.";

    private const string ProtectionOff =
        "No restore point was created because System Protection is turned off. To turn it on, open 'Create a restore point' from the Start menu, select your Windows drive and choose Configure.";

    public const string Unexpected =
        "No restore point was created because Windows reported an unexpected problem with System Restore. Installing continues.";

    /// <summary>
    /// A restore point's CIM creation time ("20261223101500.000000-000"), or null when it is missing or
    /// malformed: the time is only shown to the user, so a bad value must not stop the restore point check.
    /// </summary>
    public static DateTime? ParseCreationTime(string? cim)
    {
        if (string.IsNullOrWhiteSpace(cim))
        {
            return null;
        }

        try
        {
            return ManagementDateTimeConverter.ToDateTime(cim);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public static string ForReturnValue(uint code) => code switch
    {
        // ERROR_SERVICE_DISABLED (1058) as a Win32 code or an HRESULT: System Restore / VSS is turned off.
        1058 or 0x80070422 => ProtectionOff,

        // ERROR_ACCESS_DENIED.
        5 or 0x80070005 => NotElevated,

        // ERROR_DISK_FULL.
        112 or 0x80070070 => "No restore point was created because the Windows drive is out of space. Free up some space and try again.",
        _ => $"Windows did not create a restore point (error 0x{code.ToString("X8", CultureInfo.InvariantCulture)}). Check that System Protection is turned on for your Windows drive.",
    };

    public static string ForManagementStatus(ManagementStatus status, string detail) => status switch
    {
        ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace or ManagementStatus.NotFound =>
            "No restore point was created because System Restore is not available on this edition of Windows.",
        ManagementStatus.AccessDenied => NotElevated,
        _ => $"No restore point was created: Windows Management Instrumentation reported \"{detail.Trim()}\".",
    };

    public static string Skipped(DateTime? latest) =>
        "Windows skipped the restore point because one was already created recently (Windows allows one every 24 hours by default)" +
        (latest is { } when ? $"; the most recent is from {when.ToString("g", CultureInfo.CurrentCulture)}." : ".") +
        " That earlier restore point can still be used to undo changes.";
}
