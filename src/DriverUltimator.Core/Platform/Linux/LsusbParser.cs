using System.Globalization;
using System.Text.RegularExpressions;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>
/// Reads device names from plain <c>lsusb</c> output, e.g.
/// "Bus 001 Device 004: ID 8087:0aaa Intel Corp. Bluetooth 9460/9560 Jefferson Peak (JfP)".
/// </summary>
internal static partial class LsusbParser
{
    /// <summary>Maps (bus number, device number) to the description lsusb shows. Lines without one are skipped.</summary>
    public static IReadOnlyDictionary<(int Bus, int Device), string> Parse(string? output)
    {
        var result = new Dictionary<(int, int), string>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return result;
        }

        foreach (var line in ProcessRunnerExtensions.SplitLines(output))
        {
            var m = LineRegex().Match(line);
            if (!m.Success)
            {
                continue;
            }

            var description = m.Groups[3].Value.Trim();
            if (description.Length == 0)
            {
                continue;
            }

            var bus = int.Parse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture);
            var dev = int.Parse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture);
            result[(bus, dev)] = description;
        }

        return result;
    }

    [GeneratedRegex(@"^\s*Bus\s+(\d+)\s+Device\s+(\d+):\s+ID\s+[0-9A-Fa-f]{4}:[0-9A-Fa-f]{4}\s?(.*)$")]
    private static partial Regex LineRegex();
}
