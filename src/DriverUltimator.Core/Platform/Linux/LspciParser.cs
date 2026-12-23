using System.Text.RegularExpressions;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>One PCI device from <c>lspci -vmmnnk -D</c> or from sysfs. IDs are upper-case hex.</summary>
internal sealed record PciRecord
{
    /// <summary>Domain-qualified address, e.g. "0000:00:02.0".</summary>
    public required string Slot { get; init; }

    public string? ClassName { get; init; }

    /// <summary>Base class and subclass, e.g. "0300".</summary>
    public string? ClassCode { get; init; }

    public string? VendorName { get; init; }

    public string? VendorId { get; init; }

    public string? DeviceName { get; init; }

    public string? DeviceId { get; init; }

    public string? SubVendorName { get; init; }

    public string? SubVendorId { get; init; }

    public string? SubDeviceId { get; init; }

    /// <summary>Revision as two hex digits, e.g. "07".</summary>
    public string? Revision { get; init; }

    /// <summary>Programming interface as two hex digits, e.g. "30".</summary>
    public string? ProgIf { get; init; }

    /// <summary>Kernel driver bound to the device right now, e.g. "i915". Null when none is bound.</summary>
    public string? Driver { get; init; }

    /// <summary>Kernel modules that say they can handle the device.</summary>
    public IReadOnlyList<string> Modules { get; init; } = [];
}

/// <summary>
/// Parses the machine-readable verbose format of <c>lspci -vmmnnk -D</c>: records separated by blank
/// lines, each line "Tag:&lt;TAB&gt;value". With -nn, names end in the numeric ID, e.g.
/// "VGA compatible controller [0300]". Unknown tags are ignored, as lspci(8) asks.
/// </summary>
internal static partial class LspciParser
{
    public static IReadOnlyList<PciRecord> Parse(string? output)
    {
        var records = new List<PciRecord>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return records;
        }

        var fields = new List<(string Tag, string Value)>();
        foreach (var raw in ProcessRunnerExtensions.SplitLines(output))
        {
            if (raw.Trim().Length == 0)
            {
                Flush(fields, records);
                continue;
            }

            var colon = raw.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            fields.Add((raw[..colon].Trim(), raw[(colon + 1)..].Trim()));
        }

        Flush(fields, records);
        return records;
    }

    /// <summary>Splits "Intel Corporation [8086]" into ("Intel Corporation", "8086"). The ID is the last bracket group.</summary>
    public static (string? Name, string? Id) SplitNameAndId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (null, null);
        }

        var m = NameIdRegex().Match(value);
        if (!m.Success)
        {
            return (value.Trim(), null);
        }

        var name = m.Groups[1].Value.Trim();
        return (name.Length == 0 ? null : name, m.Groups[2].Value.ToUpperInvariant());
    }

    private static void Flush(List<(string Tag, string Value)> fields, List<PciRecord> records)
    {
        if (fields.Count == 0)
        {
            return;
        }

        string? Get(string tag) => fields.FirstOrDefault(f => f.Tag == tag).Value;

        var slot = Get("Slot");
        if (!string.IsNullOrWhiteSpace(slot))
        {
            var cls = SplitNameAndId(Get("Class"));
            var vendor = SplitNameAndId(Get("Vendor"));
            var device = SplitNameAndId(Get("Device"));
            var svendor = SplitNameAndId(Get("SVendor"));
            var sdevice = SplitNameAndId(Get("SDevice"));
            records.Add(new PciRecord
            {
                Slot = NormalizeSlot(slot),
                ClassName = cls.Name,
                ClassCode = cls.Id,
                VendorName = vendor.Name,
                VendorId = vendor.Id,
                DeviceName = device.Name,
                DeviceId = device.Id,
                SubVendorName = svendor.Name,
                SubVendorId = svendor.Id,
                SubDeviceId = sdevice.Id,
                // lspci leaves out Rev and ProgIf when they are zero; sysfs and Windows still show REV_00.
                Revision = Hex2(Get("Rev")) ?? "00",
                ProgIf = Hex2(Get("ProgIf")) ?? "00",
                Driver = string.IsNullOrWhiteSpace(Get("Driver")) ? null : Get("Driver"),
                Modules = [.. fields.Where(f => f.Tag == "Module" && f.Value.Length > 0).Select(f => f.Value)],
            });
        }

        fields.Clear();
    }

    /// <summary>Adds the "0000:" domain when lspci left it out.</summary>
    internal static string NormalizeSlot(string slot)
    {
        var s = slot.Trim().ToLowerInvariant();
        return s.Count(c => c == ':') == 1 ? "0000:" + s : s;
    }

    private static string? Hex2(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var v = value.Trim();
        if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            v = v[2..];
        }

        return v.ToUpperInvariant().PadLeft(2, '0');
    }

    [GeneratedRegex(@"^(.*?)\s*\[([0-9A-Fa-f]{4})\]\s*$")]
    private static partial Regex NameIdRegex();
}
