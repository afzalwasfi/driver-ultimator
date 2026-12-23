using System.Text.RegularExpressions;
using DriverUltimator.Core.Platform.Linux;

namespace DriverUltimator.Core.Sources.Linux;

/// <summary>A package the package manager can upgrade.</summary>
internal sealed record UpgradablePackage(string Name, string NewVersion, string? OldVersion);

/// <summary>Parsers for the "what can be upgraded" output of apt, dnf, zypper and pacman.</summary>
internal static partial class UpgradableListParsers
{
    /// <summary>
    /// <c>apt list --upgradable</c>: "linux-firmware/noble-updates 20240318.git3b128b60-0ubuntu2.5 all [upgradable from: 20240318.git3b128b60-0ubuntu2.4]".
    /// The "Listing..." header and warnings are skipped.
    /// </summary>
    public static IReadOnlyList<UpgradablePackage> ParseApt(string? output) =>
        Lines(output)
            .Select(l => AptRegex().Match(l))
            .Where(m => m.Success)
            .Select(m => new UpgradablePackage(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Success ? m.Groups[3].Value.Trim() : null))
            .ToList();

    /// <summary>
    /// <c>dnf -q check-update</c>: "kernel.x86_64   6.11.5-300.fc41   updates". Long names wrap onto
    /// their own line (dnf 4). dnf5 prints an "Upgrades" heading above the list in newer releases.
    /// Parsing stops at the "Obsoleting Packages" (dnf 4) or "Obsoleting packages" (dnf5) section.
    /// </summary>
    public static IReadOnlyList<UpgradablePackage> ParseDnf(string? output)
    {
        var result = new List<UpgradablePackage>();
        string? pending = null;
        foreach (var line in Lines(output))
        {
            if (line.StartsWith("Obsoleting", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (pending is not null)
            {
                tokens = [pending, .. tokens];
                pending = null;
            }

            if (tokens.Length == 1)
            {
                // Only a "name.arch" can wrap; a lone word such as dnf5's "Upgrades" heading is not a package.
                pending = tokens[0].LastIndexOf('.') > 0 ? tokens[0] : null;
                continue;
            }

            if (tokens.Length != 3 || !tokens[1].Any(char.IsAsciiDigit))
            {
                continue;
            }

            var dot = tokens[0].LastIndexOf('.');
            if (dot <= 0)
            {
                continue;
            }

            result.Add(new UpgradablePackage(tokens[0][..dot], tokens[1], null));
        }

        return result;
    }

    /// <summary>
    /// <c>zypper -q list-updates</c>: a table "S | Repository | Name | Current Version | Available Version | Arch".
    /// Columns are located by the header row.
    /// </summary>
    public static IReadOnlyList<UpgradablePackage> ParseZypper(string? output)
    {
        var result = new List<UpgradablePackage>();
        int name = 2, current = 3, available = 4;
        foreach (var line in Lines(output))
        {
            if (!line.Contains('|', StringComparison.Ordinal))
            {
                continue;
            }

            var cells = line.Split('|').Select(c => c.Trim()).ToArray();
            if (cells.Contains("Name") && cells.Contains("Available Version"))
            {
                name = Array.IndexOf(cells, "Name");
                current = Array.IndexOf(cells, "Current Version");
                available = Array.IndexOf(cells, "Available Version");
                continue;
            }

            if (cells.Length <= Math.Max(name, available) || cells[name].Length == 0 || cells[name].All(c => c == '-' || c == '+'))
            {
                continue;
            }

            var old = current >= 0 && current < cells.Length && cells[current].Length > 0 ? cells[current] : null;
            result.Add(new UpgradablePackage(cells[name], cells[available], old));
        }

        return result;
    }

    /// <summary>
    /// <c>checkupdates</c> or <c>pacman -Qu</c>: "linux 6.12.1.arch1-1 -&gt; 6.12.4.arch1-1". pacman -Qu also
    /// lists IgnorePkg packages as "... [ignored]", which pacman -Syu will not touch; checkupdates drops
    /// every bracketed line, and so does this parser.
    /// </summary>
    public static IReadOnlyList<UpgradablePackage> ParsePacman(string? output) =>
        Lines(output)
            .Select(l => PacmanRegex().Match(l))
            .Where(m => m.Success)
            .Select(m => new UpgradablePackage(m.Groups[1].Value, m.Groups[3].Value, m.Groups[2].Value))
            .ToList();

    /// <summary>The "Candidate:" version from <c>apt-cache policy &lt;pkg&gt;</c>, or null when there is none.</summary>
    public static string? ParseAptCandidate(string? output)
    {
        foreach (var line in Lines(output))
        {
            var m = CandidateRegex().Match(line);
            if (m.Success)
            {
                var v = m.Groups[1].Value;
                return v == "(none)" ? null : v;
            }
        }

        return null;
    }

    private static IEnumerable<string> Lines(string? output) =>
        string.IsNullOrEmpty(output)
            ? []
            : ProcessRunnerExtensions.SplitLines(output).Select(l => l.TrimEnd()).Where(l => l.Length > 0);

    [GeneratedRegex(@"^([^\s/]+)/\S+\s+(\S+)\s+\S+(?:\s+\[upgradable from:\s*([^\]]+)\])?")]
    private static partial Regex AptRegex();

    [GeneratedRegex(@"^(\S+)\s+(\S+)\s+->\s+([^\s\[\]]+)\s*$")]
    private static partial Regex PacmanRegex();

    [GeneratedRegex(@"^\s*Candidate:\s*(\S+)")]
    private static partial Regex CandidateRegex();
}
