using System.Text.RegularExpressions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Engine;

/// <summary>
/// The order drivers are installed in, following PC makers' usual guidance:
/// chipset and platform first, then graphics (display audio needs the graphics driver
/// in place before it can attach), then everything else, and network drivers last, because
/// installing one briefly takes the PC offline and would cut off the downloads after it.
/// Firmware goes at the very end, and the BIOS after all other firmware, because a BIOS
/// update may restart the PC by itself.
/// </summary>
public static partial class InstallOrder
{
    public const int Platform = 0;
    public const int Graphics = 1;
    public const int Other = 2;
    public const int Network = 3;
    public const int Firmware = 4;
    public const int Bios = 5;

    private static readonly string[] PlatformWords = ["chipset", "serial io", "management engine", "dynamic platform", "thermal", "rapid storage", "smbus", "pmc"];
    private static readonly string[] GraphicsWords = ["graphics", "video", "display driver", "display adapter", "vga"];
    private static readonly string[] NetworkWords = ["network", "wlan", "wi-fi", "wifi", "wireless lan", "ethernet", " net ", " - net - ", "lan driver", "wwan", "mobile broadband"];

    public static int Rank(DriverOffer offer)
    {
        ArgumentNullException.ThrowIfNull(offer);
        if (LooksLikeFirmware(offer))
        {
            return BiosRegex().IsMatch($"{offer.Category} {offer.Title}") ? Bios : Firmware;
        }

        var text = $" {offer.Category} {offer.Title} ".ToLowerInvariant();
        if (Contains(text, NetworkWords))
        {
            return Network;
        }

        if (Contains(text, PlatformWords))
        {
            return Platform;
        }

        // "Display audio" and "audio" packages are not graphics drivers.
        if (Contains(text, GraphicsWords) && !text.Contains("audio", StringComparison.Ordinal))
        {
            return Graphics;
        }

        return Other;
    }

    /// <summary>
    /// True for BIOS and firmware updates, whether or not the source flagged them. Catalogs file firmware
    /// under device categories (Lenovo lists "Intel Management Engine Firmware" under chipset), and the
    /// device-scan sources flag firmware by category only, so the title is checked too. Such an offer must
    /// never be installed first, and should not be pre-selected.
    /// </summary>
    public static bool LooksLikeFirmware(DriverOffer offer)
    {
        ArgumentNullException.ThrowIfNull(offer);
        return offer.IsFirmware || FirmwareRegex().IsMatch($"{offer.Category} {offer.Title}");
    }

    /// <summary>Stable sort: offers with the same rank keep their original order.</summary>
    public static IReadOnlyList<DriverOffer> Sort(IEnumerable<DriverOffer> offers) =>
        offers.Select((o, i) => (o, i)).OrderBy(x => Rank(x.o)).ThenBy(x => x.i).Select(x => x.o).ToList();

    private static bool Contains(string text, string[] words) =>
        words.Any(w => text.Contains(w, StringComparison.Ordinal));

    // "FW" is matched in capitals only, as Lenovo writes it ("USB Hub FW Utility").
    [GeneratedRegex(@"(?i:\bbios\b|\buefi\b|firmware)|\bFW\b", RegexOptions.CultureInvariant)]
    private static partial Regex FirmwareRegex();

    [GeneratedRegex(@"\bbios\b|\buefi\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BiosRegex();
}
