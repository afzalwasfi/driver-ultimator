using System.Net;
using System.Text.RegularExpressions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>What an update's details page says about where it installs.</summary>
/// <param name="HardwareIds">The supported hardware IDs, upper-cased.</param>
/// <param name="Architecture">"AMD64", "X86", "ARM64", or null when the page does not say.</param>
internal sealed record MuCatalogDetails(IReadOnlyList<string> HardwareIds, string? Architecture)
{
    public static MuCatalogDetails Parse(string html) =>
        new(MuCatalogDetailsParser.SupportedHardwareIds(html), MuCatalogDetailsParser.Architecture(html));
}

/// <summary>
/// Pure parser for an update's details page (ScopedViewInline.aspx). A hardware ID search also returns
/// packages built for other PC makers: for this PC's UHD 620 (SUBSYS_83B2103C) the newest search hit,
/// 31.0.101.2145, lists only Dell IDs such as pci\ven_8086&amp;dev_5917&amp;subsys_087a1028 and would not
/// install. So a row is only offered when its supported IDs include one of the device's own IDs.
/// </summary>
internal static partial class MuCatalogDetailsParser
{
    /// <summary>
    /// The "Architecture:" field, upper-cased ("AMD64", "X86", "ARM64"), or null when the page has none.
    /// Search results do not show it, and titles rarely do: Conexant 8.65.320.70 is listed twice under the
    /// same title, once for AMD64 (4381ef7a-…) and once for X86 (7bd9aaca-…), with the same hardware IDs.
    /// </summary>
    public static string? Architecture(string html)
    {
        var m = ArchitectureRegex().Match(html);
        if (!m.Success)
        {
            return null;
        }

        var text = MuCatalogSearchParser.CleanText(m.Groups[1].Value).ToUpperInvariant();
        return text.Length == 0 || text == "N/A" ? null : text;
    }

    /// <summary>
    /// True when a package built for <paramref name="architecture"/> (as the details page names it) installs on a
    /// PC of <paramref name="systemArchitecture"/> ("x64", "arm64", "x86"). An unknown architecture fits, so a
    /// page without the field does not hide a package. Kernel drivers do not cross architectures: ARM64 Windows
    /// cannot load AMD64 or X86 drivers, and 64-bit Windows cannot load X86 ones.
    /// </summary>
    public static bool FitsArchitecture(string? architecture, string systemArchitecture)
    {
        if (string.IsNullOrWhiteSpace(architecture))
        {
            return true;
        }

        var wanted = systemArchitecture.ToUpperInvariant() switch
        {
            "X64" or "AMD64" => "AMD64",
            "ARM64" => "ARM64",
            "X86" => "X86",
            _ => null,
        };
        return wanted is null || architecture
            .Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Any(a => a.Equals(wanted, StringComparison.OrdinalIgnoreCase) || (wanted == "AMD64" && a.Equals("X64", StringComparison.OrdinalIgnoreCase)));
    }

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

    // <div id="archDiv"><span ...>Architecture:</span> AMD64 </div>
    [GeneratedRegex(@"id=""archDiv""[^>]*>\s*(?:<span[^>]*>[^<]*</span>)?([^<]*)</div>", RegexOptions.IgnoreCase)]
    private static partial Regex ArchitectureRegex();
}
