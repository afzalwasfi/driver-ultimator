using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Engine;

/// <summary>
/// The order drivers are installed in, following PC makers' usual guidance:
/// chipset and platform first, then graphics (display audio needs the graphics driver
/// in place before it can attach), then everything else, and network drivers last, because
/// installing one briefly takes the PC offline and would cut off the downloads after it.
/// Firmware and BIOS go at the very end.
/// </summary>
public static class InstallOrder
{
    public const int Platform = 0;
    public const int Graphics = 1;
    public const int Other = 2;
    public const int Network = 3;
    public const int Firmware = 4;

    private static readonly string[] PlatformWords = ["chipset", "serial io", "management engine", "dynamic platform", "thermal", "rapid storage", "smbus", "pmc"];
    private static readonly string[] GraphicsWords = ["graphics", "video", "display driver", "display adapter", "vga"];
    private static readonly string[] NetworkWords = ["network", "wlan", "wi-fi", "wifi", "wireless lan", "ethernet", " net ", " - net - ", "lan driver", "wwan", "mobile broadband"];

    public static int Rank(DriverOffer offer)
    {
        ArgumentNullException.ThrowIfNull(offer);
        if (offer.IsFirmware)
        {
            return Firmware;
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

    /// <summary>Stable sort: offers with the same rank keep their original order.</summary>
    public static IReadOnlyList<DriverOffer> Sort(IEnumerable<DriverOffer> offers) =>
        offers.Select((o, i) => (o, i)).OrderBy(x => Rank(x.o)).ThenBy(x => x.i).Select(x => x.o).ToList();

    private static bool Contains(string text, string[] words) =>
        words.Any(w => text.Contains(w, StringComparison.Ordinal));
}
