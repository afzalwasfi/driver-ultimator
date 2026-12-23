using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>A USB device read from /sys/bus/usb/devices. Hex values are upper-case.</summary>
internal sealed record UsbSysfsDevice
{
    /// <summary>Port path such as "1-2" or "3-1.4".</summary>
    public required string Port { get; init; }

    public required string VendorId { get; init; }

    public required string ProductId { get; init; }

    /// <summary>bcdDevice, e.g. "0001".</summary>
    public string? Revision { get; init; }

    public string? DeviceClass { get; init; }

    public int BusNumber { get; init; } = -1;

    public int DeviceNumber { get; init; } = -1;

    public string? Product { get; init; }

    public string? Manufacturer { get; init; }

    /// <summary>bInterfaceClass of each interface, e.g. ["E0", "E0"].</summary>
    public IReadOnlyList<string> InterfaceClasses { get; init; } = [];

    /// <summary>Drivers bound to any interface, e.g. ["btusb"].</summary>
    public IReadOnlyList<string> BoundDrivers { get; init; } = [];
}

/// <summary>Turns a <see cref="PciRecord"/> into a <see cref="DeviceInfo"/> with Windows-style hardware IDs.</summary>
internal static class PciDeviceMapper
{
    /// <param name="record">The parsed device.</param>
    /// <param name="moduleVersion">Version reported by modinfo for the bound driver, if any.</param>
    /// <param name="kernelRelease">Used as the driver version for in-kernel drivers without their own version.</param>
    public static DeviceInfo ToDevice(PciRecord record, string? moduleVersion, string kernelRelease)
    {
        var friendly = DeviceClasses.PciFriendlyClass(record.ClassCode);
        var missing = record.Driver is null && !DeviceClasses.IsNormallyDriverlessPci(record.ClassCode);
        var (hardwareIds, compatibleIds) = BuildIds(record);

        return new DeviceInfo
        {
            InstanceId = "pci:" + record.Slot,
            Name = Name(record, friendly),
            DeviceClass = friendly,
            Manufacturer = record.VendorName,
            HardwareIds = hardwareIds,
            CompatibleIds = compatibleIds,
            DriverName = record.Driver,

            // Devices that normally run without a driver count as fine, so they need a version
            // (the kernel's) or the scan engine would report them as missing a driver.
            DriverVersion = missing ? null : moduleVersion ?? kernelRelease,
            DriverProvider = record.Driver is null ? null : moduleVersion is null ? "Linux kernel" : null,
            State = missing ? DeviceState.MissingDriver : DeviceState.Ok,
            Bus = "PCI",
            VendorId = record.VendorId,
            ProductId = record.DeviceId,
        };
    }

    internal static (IReadOnlyList<string> HardwareIds, IReadOnlyList<string> CompatibleIds) BuildIds(PciRecord r)
    {
        if (r.VendorId is null || r.DeviceId is null)
        {
            return ([], []);
        }

        var chip = $@"PCI\VEN_{r.VendorId}&DEV_{r.DeviceId}";
        var subsys = r.SubVendorId is not null && r.SubDeviceId is not null ? $"&SUBSYS_{r.SubDeviceId}{r.SubVendorId}" : null;
        var rev = r.Revision is not null ? $"&REV_{r.Revision}" : null;
        var cc = r.ClassCode;
        var ccFull = cc is not null ? cc + (r.ProgIf ?? "00") : null;

        // Same order as Windows: most specific first. Chip-only IDs are hardware IDs when there is
        // no subsystem, and compatible IDs otherwise.
        List<string> chipIds = rev is null ? [chip] : [chip + rev, chip];
        var hw = new List<string>();
        var compatible = new List<string>();
        if (subsys is not null)
        {
            if (rev is not null)
            {
                hw.Add(chip + subsys + rev);
            }

            hw.Add(chip + subsys);
            compatible.AddRange(chipIds);
        }
        else
        {
            hw.AddRange(chipIds);
        }

        if (cc is not null)
        {
            hw.Add($"{chip}&CC_{ccFull}");
            hw.Add($"{chip}&CC_{cc}");
            compatible.Add($@"PCI\VEN_{r.VendorId}&CC_{ccFull}");
            compatible.Add($@"PCI\VEN_{r.VendorId}&CC_{cc}");
        }

        compatible.Add($@"PCI\VEN_{r.VendorId}");
        if (cc is not null)
        {
            compatible.Add($@"PCI\CC_{ccFull}");
            compatible.Add($@"PCI\CC_{cc}");
        }

        return (hw, compatible);
    }

    private static string Name(PciRecord r, string friendly)
    {
        if (!string.IsNullOrWhiteSpace(r.DeviceName) && !r.DeviceName.Equals("Device", StringComparison.Ordinal))
        {
            return r.DeviceName;
        }

        var what = r.ClassName ?? friendly + " device";
        return $"{what} [{r.VendorId}:{r.DeviceId}]";
    }
}

/// <summary>Turns a <see cref="UsbSysfsDevice"/> into a <see cref="DeviceInfo"/>.</summary>
internal static class UsbDeviceMapper
{
    private const string HubClass = "09";

    public static DeviceInfo ToDevice(UsbSysfsDevice usb, string? lsusbName, string? moduleVersion, string kernelRelease)
    {
        var hasDriver = usb.BoundDrivers.Count > 0;
        var isHub = usb.DeviceClass == HubClass || usb.InterfaceClasses.Contains(HubClass);
        var missing = !hasDriver && !isHub && usb.InterfaceClasses.Any(DeviceClasses.UsbInterfaceNeedsKernelDriver);
        var chip = $@"USB\VID_{usb.VendorId}&PID_{usb.ProductId}";

        return new DeviceInfo
        {
            InstanceId = "usb:" + usb.Port,
            Name = lsusbName ?? JoinName(usb.Manufacturer, usb.Product) ?? $"USB device [{usb.VendorId}:{usb.ProductId}]",
            DeviceClass = DeviceClasses.UsbFriendlyClass(PickClass(usb)),
            Manufacturer = usb.Manufacturer,
            HardwareIds = usb.Revision is null ? [chip] : [$"{chip}&REV_{usb.Revision}", chip],
            DriverName = hasDriver ? string.Join(", ", usb.BoundDrivers) : null,
            DriverVersion = missing ? null : moduleVersion ?? kernelRelease,
            DriverProvider = hasDriver && moduleVersion is null ? "Linux kernel" : null,
            State = missing ? DeviceState.MissingDriver : DeviceState.Ok,
            Bus = "USB",
            VendorId = usb.VendorId,
            ProductId = usb.ProductId,
        };
    }

    /// <summary>The device class when it is specific, otherwise the first meaningful interface class.</summary>
    private static string? PickClass(UsbSysfsDevice usb)
    {
        if (usb.DeviceClass is not null and not "00" and not "EF" and not "FF")
        {
            return usb.DeviceClass;
        }

        return usb.InterfaceClasses.FirstOrDefault(c => c is not "FF" and not "FE" and not "0A")
            ?? usb.InterfaceClasses.FirstOrDefault()
            ?? usb.DeviceClass;
    }

    private static string? JoinName(string? manufacturer, string? product) => (manufacturer, product) switch
    {
        (null, null) => null,
        (null, _) => product,
        (_, null) => manufacturer,
        _ => product!.StartsWith(manufacturer!, StringComparison.OrdinalIgnoreCase) ? product : $"{manufacturer} {product}",
    };
}
