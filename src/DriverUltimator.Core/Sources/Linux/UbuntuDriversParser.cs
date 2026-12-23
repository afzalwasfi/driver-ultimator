using System.Text.RegularExpressions;
using DriverUltimator.Core.Platform.Linux;

namespace DriverUltimator.Core.Sources.Linux;

/// <summary>One "driver :" line: the package and its tags ("distro", "non-free", "recommended", "builtin", ...).</summary>
internal sealed record UbuntuDriverPackage(string Package, IReadOnlyList<string> Tags)
{
    public bool IsRecommended => Tags.Contains("recommended");

    public bool IsBuiltin => Tags.Contains("builtin");
}

/// <summary>One "== /sys/devices/... ==" block from <c>ubuntu-drivers devices</c>.</summary>
internal sealed record UbuntuDriverDevice(string SysPath, string? PciSlot, string? Modalias, string? Vendor, string? Model, IReadOnlyList<UbuntuDriverPackage> Drivers);

/// <summary>
/// Parses <c>ubuntu-drivers devices</c>. Each device prints "== &lt;sysfs path&gt; ==", then
/// "%-9s: %s" lines (modalias, vendor, model, ...) and one "driver   : &lt;pkg&gt; - &lt;tags&gt;" line per package.
/// </summary>
internal static partial class UbuntuDriversParser
{
    public static IReadOnlyList<UbuntuDriverDevice> Parse(string? output)
    {
        var devices = new List<UbuntuDriverDevice>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return devices;
        }

        string? path = null;
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var drivers = new List<UbuntuDriverPackage>();

        void Flush()
        {
            if (path is not null)
            {
                devices.Add(new UbuntuDriverDevice(path, PciSlotOf(path), fields.GetValueOrDefault("modalias"), fields.GetValueOrDefault("vendor"), fields.GetValueOrDefault("model"), [.. drivers]));
            }

            path = null;
            fields.Clear();
            drivers.Clear();
        }

        foreach (var raw in ProcessRunnerExtensions.SplitLines(output))
        {
            var line = raw.Trim();
            var header = HeaderRegex().Match(line);
            if (header.Success)
            {
                Flush();
                path = header.Groups[1].Value;
                continue;
            }

            // Split on the first colon only: modalias values contain colons too.
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (path is null || colon <= 0)
            {
                continue;
            }

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (key == "driver")
            {
                var m = DriverRegex().Match(value);
                if (m.Success)
                {
                    drivers.Add(new UbuntuDriverPackage(m.Groups[1].Value, m.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
                }
            }
            else
            {
                fields[key] = value;
            }
        }

        Flush();
        return devices;
    }

    /// <summary>"0000:01:00.0" when the sysfs path ends in a PCI address, otherwise null.</summary>
    internal static string? PciSlotOf(string sysPath)
    {
        var last = sysPath.TrimEnd('/').Split('/')[^1];
        return PciSlotRegex().IsMatch(last) ? last.ToLowerInvariant() : null;
    }

    [GeneratedRegex(@"^==\s*(.+?)\s*==$")]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"^(\S+)\s+-\s*(.*)$")]
    private static partial Regex DriverRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{4}:[0-9a-fA-F]{2}:[0-9a-fA-F]{2}\.[0-7]$")]
    private static partial Regex PciSlotRegex();
}
