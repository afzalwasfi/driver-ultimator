using System.Text.RegularExpressions;

namespace DriverUltimator.Core.Matching;

/// <summary>Parsed pieces of a Windows-style hardware ID such as "PCI\VEN_8086&amp;DEV_5917&amp;SUBSYS_83B2103C&amp;REV_07".</summary>
public sealed partial record HardwareId(string Bus, string? Vendor, string? Device, string? SubSys, string? Revision, string Raw)
{
    /// <summary>
    /// Parses PCI (VEN_/DEV_/SUBSYS_/REV_), USB (VID_/PID_/REV_) and HDAUDIO (VEN_/DEV_/SUBSYS_) IDs.
    /// Returns null for IDs without a vendor and device part.
    /// </summary>
    public static HardwareId? TryParse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var upper = raw.Trim().ToUpperInvariant();
        var slash = upper.IndexOf('\\', StringComparison.Ordinal);
        var bus = slash > 0 ? upper[..slash] : string.Empty;
        var vendor = Field(VendorRegex(), upper);
        var device = Field(DeviceRegex(), upper);
        if (vendor is null || device is null)
        {
            return null;
        }

        return new HardwareId(bus, vendor, device, Field(SubSysRegex(), upper), Field(RevRegex(), upper), upper);
    }

    /// <summary>True when both IDs name the same vendor and device (ignoring subsystem and revision).</summary>
    public bool SameChip(HardwareId other) =>
        string.Equals(Vendor, other.Vendor, StringComparison.Ordinal) &&
        string.Equals(Device, other.Device, StringComparison.Ordinal);

    /// <summary>"VEN_8086&amp;DEV_5917" style key, handy for lookups.</summary>
    public string ChipKey => $"{Vendor}:{Device}";

    private static string? Field(Regex regex, string text)
    {
        var m = regex.Match(text);
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex(@"(?:VEN|VID)_([0-9A-F]{4})")]
    private static partial Regex VendorRegex();

    [GeneratedRegex(@"(?:DEV|PID)_([0-9A-F]{4})")]
    private static partial Regex DeviceRegex();

    [GeneratedRegex(@"SUBSYS_([0-9A-F]{8})")]
    private static partial Regex SubSysRegex();

    [GeneratedRegex(@"REV_([0-9A-F]{2,4})")]
    private static partial Regex RevRegex();
}
