namespace DriverUltimator.Core.Models;

public enum DeviceState
{
    /// <summary>The device has a working driver.</summary>
    Ok,

    /// <summary>No driver is installed (Windows problem code 28, or no kernel driver bound on Linux).</summary>
    MissingDriver,

    /// <summary>A driver is installed but the device reports a problem.</summary>
    Problem,
}

/// <summary>A hardware device found on this machine.</summary>
public sealed record DeviceInfo
{
    /// <summary>Stable per-machine ID, e.g. "PCI\VEN_8086&amp;DEV_5917&amp;SUBSYS_83B2103C&amp;REV_07\3&amp;11583659&amp;0&amp;10" or "pci:0000:00:02.0".</summary>
    public required string InstanceId { get; init; }

    /// <summary>Friendly name shown to the user, e.g. "Intel(R) UHD Graphics 620".</summary>
    public required string Name { get; init; }

    /// <summary>Device class, e.g. "Display", "Net", "MEDIA", "Bluetooth".</summary>
    public string? DeviceClass { get; init; }

    public string? Manufacturer { get; init; }

    /// <summary>Hardware IDs, most specific first, upper-case, e.g. "PCI\VEN_8086&amp;DEV_5917&amp;SUBSYS_83B2103C&amp;REV_07".</summary>
    public IReadOnlyList<string> HardwareIds { get; init; } = [];

    public IReadOnlyList<string> CompatibleIds { get; init; } = [];

    /// <summary>Installed driver version, or null when no driver is installed.</summary>
    public string? DriverVersion { get; init; }

    public DateOnly? DriverDate { get; init; }

    public string? DriverProvider { get; init; }

    /// <summary>Kernel module or INF name, e.g. "i915" or "oem42.inf".</summary>
    public string? DriverName { get; init; }

    public DeviceState State { get; init; } = DeviceState.Ok;

    /// <summary>Windows Configuration Manager problem code (28 = no driver). Null on Linux.</summary>
    public int? ProblemCode { get; init; }

    /// <summary>Bus the device sits on: "PCI", "USB", "ACPI", "HID", ...</summary>
    public string? Bus { get; init; }

    /// <summary>PCI/USB vendor ID in upper-case hex, e.g. "8086" or "10DE".</summary>
    public string? VendorId { get; init; }

    /// <summary>PCI/USB device (product) ID in upper-case hex, e.g. "5917".</summary>
    public string? ProductId { get; init; }

    /// <summary>
    /// True when the installed driver is a generic stand-in (for example
    /// "Microsoft Basic Display Adapter"), so a vendor driver should be treated as missing.
    /// </summary>
    public bool UsesGenericDriver { get; init; }
}
