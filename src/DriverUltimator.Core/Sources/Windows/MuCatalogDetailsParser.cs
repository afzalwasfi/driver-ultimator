using System.Net;
using System.Text.RegularExpressions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// Pure parser for an update's details page (ScopedViewInline.aspx). A hardware ID search also returns
/// packages built for other PC makers: for this PC's UHD 620 (SUBSYS_83B2103C) the newest search hit,
/// 31.0.101.2145, lists only Dell IDs such as pci\ven_8086&amp;dev_5917&amp;subsys_087a1028 and would not
/// install. So a row is only offered when its supported IDs include one of the device's own IDs.
/// </summary>
internal static partial class MuCatalogDetailsParser
{
    /// <summary>The "Supported Hardware IDs" list, upper-cased. Empty when the page has none.</summary>
    public static IReadOnlyList<string> SupportedHardwareIds(string html)
    {
        var start = html.IndexOf("id=\"driverhwIDs\"", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return [];
        }

        var end = html.IndexOf("id=\"driverupdateIDs\"", start, StringComparison.OrdinalIgnoreCase);
        var block = end > start ? html[start..end] : html[start..];
        return ItemRegex().Matches(block)
            .Select(m => WebUtility.HtmlDecode(m.Groups[1].Value).Trim().ToUpperInvariant())
            .Where(id => id.Contains('\\', StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// True when a supported ID equals one of the IDs Windows matches drivers against: the device's hardware
    /// and compatible IDs, plus the bare chip ID (PCI\VEN_x&amp;DEV_y), which Windows always lists as a compatible ID.
    /// </summary>
    public static bool SupportsDevice(IReadOnlyList<string> supportedIds, DeviceInfo device)
    {
        var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in device.HardwareIds.Concat(device.CompatibleIds))
        {
            var trimmed = id.Trim();
            own.Add(trimmed);
            own.Add(MuCatalogSelection.ChipId(trimmed));
        }

        return supportedIds.Any(own.Contains);
    }

    [GeneratedRegex(@"<div[^>]*>\s*([^<]+?)\s*</div>")]
    private static partial Regex ItemRegex();
}
