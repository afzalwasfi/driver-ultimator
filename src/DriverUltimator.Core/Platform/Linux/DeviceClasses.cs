namespace DriverUltimator.Core.Platform.Linux;

/// <summary>
/// Friendly class names for PCI and USB class codes, and which devices normally work
/// without a kernel driver bound (so they are never reported as missing one).
/// </summary>
internal static class DeviceClasses
{
    /// <summary>
    /// PCI classes (base + subclass) that commonly have no driver bound on a healthy Linux system:
    /// host bridges, ISA/LPC and PCI-to-PCI bridges, RAM and memory controllers, interrupt/DMA/timer/RTC/IOMMU
    /// and "other" system peripherals, "other" serial bus controllers (such as the PCH SPI flash controller),
    /// signal processing and performance counters, instrumentation and unassigned functions.
    /// Kept wide on purpose: a false "driver missing" alarm does more harm than a missed one.
    /// </summary>
    private static readonly HashSet<string> DriverlessPciClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "0000", "0001",
        "0500", "0501", "0580",
        "0600", "0601", "0602", "0603", "0604", "0605", "0606", "0607", "0608", "0609", "060A", "0680",
        "0800", "0801", "0802", "0803", "0804", "0806", "0807", "0880",
        "0C80",
        "1101", "1180",
        "1300", "1301", "1302", "1303", "1304", "1380",
        "FF00",
    };

    /// <summary>
    /// USB interface classes that need a kernel driver to work: audio, CDC communications, HID,
    /// mass storage, video, audio/video and wireless controllers (Bluetooth). Vendor-specific,
    /// smart card, imaging and printer interfaces are often driven from user space (libusb, pcscd,
    /// libfprint, ipp-usb), so a missing kernel driver there is normal.
    /// </summary>
    private static readonly HashSet<string> KernelDrivenUsbInterfaceClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "01", "02", "03", "08", "0E", "10", "E0",
    };

    public static bool IsNormallyDriverlessPci(string? classCode) =>
        classCode is null || DriverlessPciClasses.Contains(classCode);

    public static bool UsbInterfaceNeedsKernelDriver(string? interfaceClass) =>
        interfaceClass is not null && KernelDrivenUsbInterfaceClasses.Contains(interfaceClass);

    /// <summary>Friendly name for a PCI class such as "0300", using the same words as Windows where they exist.</summary>
    public static string PciFriendlyClass(string? classCode)
    {
        if (classCode is null || classCode.Length < 2)
        {
            return "Other";
        }

        var code = classCode.ToUpperInvariant();
        return code switch
        {
            "0C03" => "USB",
            "0C00" => "1394",
            "0C06" => "Net",
            "0D11" => "Bluetooth",
            _ => code[..2] switch
            {
                "01" => "Storage",
                "02" => "Net",
                "03" => "Display",
                "04" => "MEDIA",
                "05" => "Memory",
                "06" or "08" or "0C" or "0E" or "11" or "13" => "System",
                "07" => "Communication",
                "09" => "Input",
                "0A" => "Docking",
                "0B" => "Processor",
                "0D" or "0F" => "Net",
                "10" => "Security",
                "12" => "Accelerator",
                _ => "Other",
            },
        };
    }

    /// <summary>Friendly name for a USB interface (or device) class such as "e0".</summary>
    public static string UsbFriendlyClass(string? usbClass) => usbClass?.ToUpperInvariant() switch
    {
        "01" or "10" => "MEDIA",
        "02" or "0A" => "Net",
        "03" => "Input",
        "06" => "Image",
        "07" => "Printer",
        "08" => "Storage",
        "09" => "USB",
        "0B" => "SmartCard",
        "0D" => "Security",
        "0E" => "Camera",
        "E0" => "Bluetooth",
        _ => "Other",
    };
}
