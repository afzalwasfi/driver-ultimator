using System.Text.RegularExpressions;
using DriverUltimator.Core.Matching;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Versioning;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>Pure decisions for the Microsoft Update Catalog source: what to search for and which row to offer.</summary>
internal static partial class MuCatalogSelection
{
    /// <summary>Device classes worth checking for newer drivers even when they already work.</summary>
    private static readonly HashSet<string> InterestingClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Display", "Net", "MEDIA", "Bluetooth", "Camera", "Image",
    };

    /// <summary>Well-known PCI/USB vendor IDs, used when Windows only knows a generic manufacturer.</summary>
    private static readonly Dictionary<string, string> VendorNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["8086"] = "Intel",
        ["8087"] = "Intel",
        ["1002"] = "AMD",
        ["1022"] = "AMD",
        ["10DE"] = "NVIDIA",
        ["10EC"] = "Realtek",
        ["0BDA"] = "Realtek",
        ["14E4"] = "Broadcom",
        ["168C"] = "Qualcomm",
        ["17CB"] = "Qualcomm",
        ["14C3"] = "MediaTek",
        ["1B21"] = "ASMedia",
        ["1217"] = "O2Micro",
        ["14F1"] = "Conexant",
        ["1912"] = "Renesas",
    };

    /// <summary>Devices without a proper driver (a problem state or a generic stand-in), plus display, network, audio, Bluetooth and camera devices.</summary>
    public static bool ShouldQuery(DeviceInfo device) =>
        device.HardwareIds.Count > 0 &&
        (NeedsDriver(device) || (device.DeviceClass is { } c && InterestingClasses.Contains(c)));

    /// <summary>State is not Ok, or Windows is using a generic stand-in driver.</summary>
    public static bool NeedsDriver(DeviceInfo device) => device.State != DeviceState.Ok || device.UsesGenericDriver;

    /// <summary>
    /// Search terms from most to least specific: the first hardware ID with its SUBSYS but without REV, then
    /// the chip alone (VEN&amp;DEV). Both are searched and pooled: the SUBSYS search finds builds made for this
    /// board, the chip search finds generic builds but also other PC makers' builds, which is why every candidate's
    /// supported hardware IDs are checked before it is offered (see <see cref="MuCatalogDetailsParser"/>).
    /// ACPI IDs are searched in their short form (see <see cref="CatalogAcpiId"/>). IDs that carry a device address
    /// are never sent (see <see cref="HasDeviceAddress"/>): the first ID without one is used, and a device whose IDs
    /// all carry one is not searched.
    /// </summary>
    public static IReadOnlyList<string> QueriesFor(DeviceInfo device)
    {
        var first = device.HardwareIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim().ToUpperInvariant())
            .FirstOrDefault(id => !HasDeviceAddress(id));
        if (first is null)
        {
            return [];
        }

        if (CatalogAcpiId(first) is { } acpi)
        {
            return [acpi];
        }

        var queries = new List<string>(2);
        var parsed = HardwareId.TryParse(first);
        if (parsed is null)
        {
            queries.Add(first);
            return queries;
        }

        var withoutRev = CutAt(first, "&REV_");
        if (parsed.SubSys is not null)
        {
            queries.Add(CutAt(withoutRev, "&CC_"));
        }

        var chip = CutAt(ChipId(first), "&MI_");
        if (!queries.Contains(chip, StringComparer.Ordinal))
        {
            queries.Add(chip);
        }

        return queries;
    }

    /// <summary>
    /// True when a hardware ID carries a device's own address, which must not leave the PC: Bluetooth IDs such as
    /// "BTHLE\DEV_A4C3F0123456" or "BTHENUM\DEV_A4C3F0123456" name the device's MAC address, and so does any run of
    /// 12 or more hex digits or a colon/dash separated MAC. The 12-digit last block of a GUID ("{0000110B-0000-1000-
    /// 8000-00805F9B34FB}", a Bluetooth service class) is not an address. The VID/PID forms that Windows lists next to
    /// them ("BTHENUM\{...}_VID&amp;0001004C_PID&amp;2004", "BTHLE\DEV_VID&amp;02045E_PID&amp;0B13") are safe to send.
    /// </summary>
    public static bool HasDeviceAddress(string hardwareId)
    {
        if (BluetoothDeviceIdRegex().IsMatch(hardwareId))
        {
            return true;
        }

        var withoutGuids = GuidRegex().Replace(hardwareId, "-");
        return HexRunRegex().IsMatch(withoutGuids) || SeparatedMacRegex().IsMatch(withoutGuids);
    }

    /// <summary>
    /// "ACPI\VEN_INT&amp;DEV_33A0" becomes "ACPI\INT33A0"; null for anything else. Windows 10 lists ACPI devices
    /// with the long form first (then "ACPI\INT33A0" and "*INT33A0"), but the catalog only indexes the short form:
    /// in December 2026 "ACPI\VEN_INT&amp;DEV_33A0" and "ACPI\VEN_HPQ&amp;DEV_6007" found nothing, while
    /// "ACPI\INT33A0" found 2 updates and "ACPI\HPQ6007" 109.
    /// </summary>
    public static string? CatalogAcpiId(string hardwareId)
    {
        var m = AcpiLongIdRegex().Match(hardwareId.Trim());
        return m.Success ? $@"ACPI\{m.Groups[1].Value}{m.Groups[2].Value}".ToUpperInvariant() : null;
    }

    /// <summary>The ID cut down to bus, vendor and device: "PCI\VEN_8086&amp;DEV_5917&amp;SUBSYS_..&amp;REV_07" gives "PCI\VEN_8086&amp;DEV_5917".</summary>
    public static string ChipId(string hardwareId) =>
        CutAt(RevOrSubsysRegex().Replace(hardwareId, string.Empty), "&CC_");

    /// <summary>The best candidate before its hardware IDs are checked; see <see cref="Rank"/>.</summary>
    public static MuCatalogRow? Choose(IEnumerable<MuCatalogRow> rows, DeviceInfo device, int build, string architecture) =>
        Rank(rows, device, build, architecture).FirstOrDefault();

    /// <summary>
    /// Candidate rows, best first: rows for this Windows version and architecture with a readable version;
    /// among them those whose title names the device's manufacturer, if any; then the newest version,
    /// then the most recently updated. The source still checks each candidate's supported hardware IDs.
    /// </summary>
    public static IReadOnlyList<MuCatalogRow> Rank(IEnumerable<MuCatalogRow> rows, DeviceInfo device, int build, string architecture)
    {
        var usable = rows
            .Where(r => r.Version is not null && MuCatalogOsRule.AppliesTo(r.Products, build) && FitsArchitecture(r.Title, architecture))
            .ToList();
        if (usable.Count == 0)
        {
            return [];
        }

        var maker = ManufacturerWord(device);
        if (maker is not null)
        {
            var preferred = usable.Where(r => r.Title.Contains(maker, StringComparison.OrdinalIgnoreCase)).ToList();
            if (preferred.Count > 0)
            {
                usable = preferred;
            }
        }

        return usable
            .OrderByDescending(r => DriverVersion.ParseOrNull(r.Version), Comparer<DriverVersion?>.Create(WindowsCatalogHelpers.CompareVersions))
            .ThenByDescending(r => r.LastUpdated)
            .ToList();
    }

    /// <summary>
    /// First word of the device manufacturer ("Intel Corporation" gives "Intel"; titles read "Intel - net - ...").
    /// Generic names such as "(Standard display types)" fall back to the PCI/USB vendor ID.
    /// </summary>
    public static string? ManufacturerWord(DeviceInfo device)
    {
        var name = device.Manufacturer?.Trim();
        if (!string.IsNullOrEmpty(name) && !name.StartsWith('(') && !device.UsesGenericDriver)
        {
            var word = new string(name.TakeWhile(char.IsLetterOrDigit).ToArray());
            if (word.Length >= 2 && !word.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) &&
                !word.Equals("Standard", StringComparison.OrdinalIgnoreCase) && !word.Equals("Generic", StringComparison.OrdinalIgnoreCase))
            {
                return word;
            }
        }

        var vendor = device.VendorId ?? device.HardwareIds.Select(HardwareId.TryParse).FirstOrDefault(h => h is not null)?.Vendor;
        return vendor is not null && VendorNames.TryGetValue(vendor, out var known) ? known : null;
    }

    /// <summary>"Drivers (Video)" becomes "Graphics", "Drivers (Networking)" becomes "Network", and so on.</summary>
    public static string Category(string classification)
    {
        var open = classification.IndexOf('(', StringComparison.Ordinal);
        var close = classification.LastIndexOf(')');
        var inner = open >= 0 && close > open ? classification[(open + 1)..close].Trim() : classification.Trim();
        return inner switch
        {
            "Video" => "Graphics",
            "Networking" => "Network",
            "Sound" => "Audio",
            "" => "Driver",
            _ => inner,
        };
    }

    private static bool FitsArchitecture(string title, string architecture)
    {
        var isArm = architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase);
        return isArm
            ? !title.Contains("x64", StringComparison.OrdinalIgnoreCase) && !title.Contains("amd64", StringComparison.OrdinalIgnoreCase)
            : !title.Contains("arm64", StringComparison.OrdinalIgnoreCase);
    }

    private static string CutAt(string id, string marker)
    {
        var i = id.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return i > 0 ? id[..i] : id;
    }

    [GeneratedRegex("&(?:REV|SUBSYS)_[0-9A-F]+", RegexOptions.IgnoreCase)]
    private static partial Regex RevOrSubsysRegex();

    [GeneratedRegex(@"^ACPI\\VEN_([0-9A-Z]+)&DEV_([0-9A-Z]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex AcpiLongIdRegex();

    // BTHENUM\DEV_<address>, BTHLE\DEV_<address>, BTHLEDEVICE\..._DEV_<address>; but not the DEV_VID&... form.
    [GeneratedRegex(@"^BTH\w*\\(?:.*_)?DEV_(?!VID&)", RegexOptions.IgnoreCase)]
    private static partial Regex BluetoothDeviceIdRegex();

    [GeneratedRegex(@"\{?[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}\}?", RegexOptions.IgnoreCase)]
    private static partial Regex GuidRegex();

    [GeneratedRegex("(?<![0-9A-F])[0-9A-F]{12,}(?![0-9A-F])", RegexOptions.IgnoreCase)]
    private static partial Regex HexRunRegex();

    [GeneratedRegex("[0-9A-F]{2}(?:[:-][0-9A-F]{2}){5}", RegexOptions.IgnoreCase)]
    private static partial Regex SeparatedMacRegex();
}
