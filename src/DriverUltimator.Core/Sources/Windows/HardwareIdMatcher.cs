using DriverUltimator.Core.Matching;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>How closely a catalog hardware ID matches a device.</summary>
internal enum MatchStrength
{
    None = 0,

    /// <summary>The device ID starts with the catalog ID (ACPI, HID and other IDs without vendor/device).</summary>
    Prefix = 1,

    /// <summary>Same bus, vendor and device; the subsystem differs or is not given.</summary>
    SameChip = 2,

    /// <summary>Same bus, vendor, device and subsystem.</summary>
    ExactSubsystem = 3,

    /// <summary>Same bus, vendor, device, subsystem and revision: the most specific ID Windows matches on.</summary>
    ExactRevision = 4,
}

/// <summary>A device with its hardware IDs parsed once, so matching thousands of catalog entries stays cheap.</summary>
internal sealed class ParsedDevice
{
    public ParsedDevice(DeviceInfo device)
    {
        Device = device;
        Ids = device.HardwareIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .Select(id => (id, HardwareId.TryParse(id)))
            .ToList();
    }

    public DeviceInfo Device { get; }

    public IReadOnlyList<(string Raw, HardwareId? Parsed)> Ids { get; }

    public static IReadOnlyList<ParsedDevice> From(IEnumerable<DeviceInfo> devices) =>
        devices.Where(d => d.HardwareIds.Count > 0).Select(d => new ParsedDevice(d)).ToList();
}

/// <summary>Matches catalog hardware IDs against the hardware IDs Windows reports for a device.</summary>
internal static class HardwareIdMatcher
{
    /// <summary>
    /// PCI, USB and HDAUDIO style IDs match on bus + vendor + device (OEM catalogs often list another
    /// board's SUBSYS for the same chip); an equal SUBSYS scores higher, and an equal SUBSYS and REV
    /// higher still. Anything else (ACPI\HPQ6001,
    /// HID\SYNA3062&amp;Col01) matches when a device ID starts with it, case-insensitively.
    /// </summary>
    public static MatchStrength Match(string catalogId, HardwareId? parsedCatalogId, ParsedDevice device)
    {
        var best = MatchStrength.None;
        foreach (var (raw, parsed) in device.Ids)
        {
            MatchStrength strength;
            if (parsedCatalogId is not null)
            {
                if (parsed is null || !string.Equals(parsed.Bus, parsedCatalogId.Bus, StringComparison.Ordinal) || !parsed.SameChip(parsedCatalogId) ||
                    !string.Equals(InterfaceOf(catalogId), InterfaceOf(raw), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                strength = ChipStrength(parsedCatalogId, parsed);
            }
            else
            {
                strength = IsPrefixOf(catalogId, raw) ? MatchStrength.Prefix : MatchStrength.None;
            }

            if (strength > best)
            {
                best = strength;
            }
        }

        return best;
    }

    /// <summary>
    /// Strength of a match between two IDs of the same chip, ranked the way Windows ranks a device's
    /// hardware IDs: SUBSYS and REV both equal, then SUBSYS equal, then vendor and device alone. A catalog
    /// REV that differs from the device's does not make the match weaker than a SUBSYS-only one.
    /// </summary>
    private static MatchStrength ChipStrength(HardwareId catalog, HardwareId device)
    {
        if (catalog.SubSys is null || !string.Equals(catalog.SubSys, device.SubSys, StringComparison.Ordinal))
        {
            return MatchStrength.SameChip;
        }

        return catalog.Revision is not null && string.Equals(catalog.Revision, device.Revision, StringComparison.Ordinal)
            ? MatchStrength.ExactRevision
            : MatchStrength.ExactSubsystem;
    }

    /// <summary>Convenience overload that parses the catalog ID itself.</summary>
    public static MatchStrength Match(string catalogId, ParsedDevice device) =>
        Match(catalogId, HardwareId.TryParse(catalogId), device);

    /// <summary>
    /// True when <paramref name="deviceId"/> starts with <paramref name="catalogId"/> (ignoring case) and the
    /// match ends on an ID boundary, so "ACPI\INT34" does not match "ACPI\INT3446".
    /// </summary>
    public static bool IsPrefixOf(string catalogId, string deviceId)
    {
        var prefix = catalogId.Trim();
        if (prefix.Length == 0 || !deviceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (deviceId.Length == prefix.Length)
        {
            return true;
        }

        var next = deviceId[prefix.Length];
        return next is '&' or '\\' || prefix[^1] is '&' or '\\';
    }

    /// <summary>True when any of the device's hardware IDs starts with <paramref name="catalogId"/>.</summary>
    public static bool AnyPrefix(string catalogId, ParsedDevice device) =>
        device.Ids.Any(id => IsPrefixOf(catalogId, id.Raw));

    /// <summary>
    /// The USB interface number ("&amp;MI_00"), or null. A driver for one interface of a composite USB device
    /// does not fit the composite parent or another interface, even though vendor and product are equal.
    /// </summary>
    internal static string? InterfaceOf(string id)
    {
        var i = id.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase);
        return i < 0 || i + 6 > id.Length ? null : id.Substring(i + 4, 2);
    }
}
