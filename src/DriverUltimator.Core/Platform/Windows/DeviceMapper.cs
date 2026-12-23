using System.Globalization;
using DriverUltimator.Core.Matching;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Windows;

/// <summary>One Win32_PnPEntity row.</summary>
internal sealed record PnpEntityRow(
    string? DeviceId,
    string? Name,
    string? PnpClass,
    string? Manufacturer,
    IReadOnlyList<string>? HardwareIds,
    IReadOnlyList<string>? CompatibleIds,
    int? ConfigManagerErrorCode,
    bool? Present);

/// <summary>One Win32_PnPSignedDriver row. <see cref="DriverDate"/> is a CIM datetime such as "20060621000000.******+***".</summary>
internal sealed record SignedDriverRow(
    string? DeviceId,
    string? DriverVersion,
    string? DriverDate,
    string? DriverProviderName,
    string? InfName);

/// <summary>
/// Joins Win32_PnPEntity and Win32_PnPSignedDriver rows into <see cref="DeviceInfo"/> records, keeping only
/// present, physical devices. Pure, so it is unit-tested against rows captured from a real PC.
/// </summary>
internal static class DeviceMapper
{
    /// <summary>Configuration Manager problem code: no driver is installed (CM_PROB_FAILED_INSTALL).</summary>
    public const int ProblemNoDriver = 28;

    /// <summary>Problem code 1 (CM_PROB_NOT_CONFIGURED): "This device is not configured correctly".</summary>
    public const int ProblemNotConfigured = 1;

    /// <summary>
    /// Enumerators that only ever create software or virtual devices: software-device and root-enumerated
    /// devices (WAN miniports, audio endpoints, print queues, VPN adapters, Hyper-V infrastructure),
    /// storage volumes and snapshots, the HAL, and the device tree root.
    /// </summary>
    private static readonly HashSet<string> VirtualEnumerators = new(StringComparer.OrdinalIgnoreCase)
    {
        "SWD", "ROOT", "STORAGE", "UMB", "HTREE", "ACPI_HAL", "SW", "SWMUXBUS", "TS_USB_HUB_ENUMERATOR",
        "TERMINPUT_BUS", "RDPBUS", "VMS_VSMP", "VMS_MP", "COMPOSITEBUS", "LPTENUM_VIRTUAL",
    };

    /// <summary>Device classes that are software constructs even when they sit on a physical bus.</summary>
    private static readonly HashSet<string> VirtualClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SoftwareComponent", "SoftwareDevice", "Volume", "VolumeSnapshot", "AudioEndpoint", "PrintQueue", "LegacyDriver",
    };

    private static readonly string[] GenericDisplayDrivers =
    [
        "Microsoft Basic Display Adapter",
        "Standard VGA Graphics Adapter",
    ];

    public static IReadOnlyList<DeviceInfo> Map(IEnumerable<PnpEntityRow> entities, IEnumerable<SignedDriverRow> drivers)
    {
        var driverById = new Dictionary<string, SignedDriverRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var driver in drivers)
        {
            if (!string.IsNullOrWhiteSpace(driver.DeviceId))
            {
                driverById.TryAdd(driver.DeviceId.Trim(), driver);
            }
        }

        var devices = new List<DeviceInfo>();
        foreach (var entity in entities)
        {
            if (string.IsNullOrWhiteSpace(entity.DeviceId) || entity.Present == false || !IsPhysical(entity.DeviceId, entity.PnpClass))
            {
                continue;
            }

            driverById.TryGetValue(entity.DeviceId.Trim(), out var driver);
            devices.Add(ToDevice(entity, driver));
        }

        return devices;
    }

    public static DeviceInfo ToDevice(PnpEntityRow entity, SignedDriverRow? driver)
    {
        var instanceId = entity.DeviceId!.Trim();
        var hardwareIds = CleanIds(entity.HardwareIds);
        var compatibleIds = CleanIds(entity.CompatibleIds);
        var parsed = hardwareIds.Select(HardwareId.TryParse).FirstOrDefault(h => h is not null);
        var driverVersion = Clean(driver?.DriverVersion);
        var name = Clean(entity.Name) ?? "Unknown device";
        var deviceClass = Clean(entity.PnpClass);
        var provider = Clean(driver?.DriverProviderName);
        var infName = Clean(driver?.InfName);

        return new DeviceInfo
        {
            InstanceId = instanceId,
            Name = name,
            DeviceClass = deviceClass,
            Manufacturer = Clean(entity.Manufacturer),
            HardwareIds = hardwareIds,
            CompatibleIds = compatibleIds,
            DriverVersion = driverVersion,
            DriverDate = ParseCimDate(driver?.DriverDate),
            DriverProvider = provider,
            DriverName = infName,
            State = StateOf(entity.ConfigManagerErrorCode, hasDriver: driverVersion is not null),
            ProblemCode = entity.ConfigManagerErrorCode is null or 0 ? null : entity.ConfigManagerErrorCode,
            Bus = parsed?.Bus is { Length: > 0 } bus ? bus : Enumerator(instanceId),
            VendorId = parsed?.Vendor,
            ProductId = parsed?.Device,
            UsesGenericDriver = IsGenericDriver(deviceClass, name, provider, infName),
        };
    }

    /// <summary>
    /// False for software and virtual devices. Physical buses (PCI, USB, HDAUDIO, ACPI, HID, BTHENUM, SCSI,
    /// DISPLAY, UEFI, INTELAUDIO, ...) are kept, as is anything unknown: hiding real hardware is worse than
    /// showing a little noise. Bluetooth protocol enumerators (BTH\MS_*) and GUID-named enumerators, which
    /// only ever belong to software bus drivers such as the Wi-Fi Direct virtual adapter, are dropped.
    /// </summary>
    public static bool IsPhysical(string instanceId, string? deviceClass)
    {
        var enumerator = Enumerator(instanceId);
        if (VirtualEnumerators.Contains(enumerator) || enumerator.StartsWith('{'))
        {
            return false;
        }

        if (instanceId.StartsWith(@"BTH\MS_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return deviceClass is null || !VirtualClasses.Contains(deviceClass.Trim());
    }

    /// <summary>
    /// 0 is OK. 28 is "no driver installed". 1 ("not configured correctly") is what Windows reports for some
    /// devices that never got a driver, so it counts as missing when no driver is bound and as a problem otherwise.
    /// Every other non-zero code (10 cannot start, 22 disabled, 43 stopped, ...) is a problem with an installed driver.
    /// </summary>
    public static DeviceState StateOf(int? problemCode, bool hasDriver) => problemCode switch
    {
        null or 0 => DeviceState.Ok,
        ProblemNoDriver => DeviceState.MissingDriver,
        ProblemNotConfigured when !hasDriver => DeviceState.MissingDriver,
        _ => DeviceState.Problem,
    };

    /// <summary>
    /// Only clear-cut cases: a display adapter running Windows' inbox basic driver ("Microsoft Basic Display
    /// Adapter" from display.inf, or the legacy "Standard VGA Graphics Adapter" from vga.inf).
    /// </summary>
    public static bool IsGenericDriver(string? deviceClass, string? name, string? provider, string? infName)
    {
        if (!string.Equals(deviceClass, "Display", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (name is not null && GenericDisplayDrivers.Any(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return string.Equals(provider, "Microsoft", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(infName, "display.inf", StringComparison.OrdinalIgnoreCase)
                || string.Equals(infName, "vga.inf", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Parses the date part of a CIM datetime ("yyyyMMddHHmmss.ffffff+UUU", where unknown parts may be '*').
    /// Uses the digits as written; converting to local time would shift midnight dates back a day.
    /// </summary>
    public static DateOnly? ParseCimDate(string? cim) =>
        cim is { Length: >= 8 } && DateOnly.TryParseExact(cim.AsSpan(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    /// <summary>"PCI" for "PCI\VEN_8086&amp;...", upper-case.</summary>
    public static string Enumerator(string instanceId)
    {
        var slash = instanceId.IndexOf('\\', StringComparison.Ordinal);
        return (slash > 0 ? instanceId[..slash] : instanceId).Trim().ToUpperInvariant();
    }

    private static List<string> CleanIds(IReadOnlyList<string>? ids) =>
        ids is null
            ? []
            : [.. ids.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim().ToUpperInvariant()).Distinct(StringComparer.Ordinal)];

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
