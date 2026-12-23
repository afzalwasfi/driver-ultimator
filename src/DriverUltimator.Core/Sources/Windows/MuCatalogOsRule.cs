using System.Text.RegularExpressions;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// Decides whether a Microsoft Update Catalog row is meant for this Windows version, from its
/// "Products" text.
/// <para>
/// How the catalog labels driver targets (checked against live searches for PCI\VEN_8086&amp;DEV_5917,
/// PCI\VEN_8086&amp;DEV_24FD and PCI\VEN_10EC&amp;DEV_8168, December 2026). Microsoft publishes one row
/// per target, so the same driver usually appears several times:
/// <list type="bullet">
/// <item>"Windows 10, version 1903 and later", "Windows 10, version 1809 and later",
/// "Windows 10 version 1803 and Later", "Windows 10 Fall Creators Update and Later",
/// "Windows 10, Vibranium and later" (Vibranium = 2004, build 19041): Windows 10 targets.</item>
/// <item>"Windows 11 Client, version 22H2 and later" (and 24H2, 25H2 ...): Windows 11 targets.</item>
/// <item>"Windows - Client, version 21H2 and later": this is Windows 11 21H2 (build 22000), the original
/// name of the Windows 11 product. Every driver listed under it that also supports Windows 10 has a separate
/// "Windows 10, ..." row, while Windows-11-only drivers (for example Realtek 10.74.1128.2024) have none.
/// It is therefore NOT offered on Windows 10.</item>
/// <item>"Windows 10 S, ..." / "Windows 11 Client S, ..." are S-mode targets and "Windows - Server, ..." is
/// Windows Server; neither counts on its own.</item>
/// </list>
/// Rule: on Windows 10 (build below 22000) a row applies when it names a Windows 10 target whose first
/// release is at or below this build. On Windows 11 a row applies when it names a Windows 11 target at or
/// below this build, or any Windows 10 target (Windows 10 drivers from 1809 on install on Windows 11).
/// </para>
/// </summary>
internal static partial class MuCatalogOsRule
{
    private static readonly Dictionary<string, int> Windows10Builds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1507"] = 10240,
        ["1511"] = 10586,
        ["1607"] = 14393,
        ["1703"] = 15063,
        ["1709"] = 16299,
        ["1803"] = 17134,
        ["1809"] = 17763,
        ["1903"] = 18362,
        ["1909"] = 18363,
        ["2004"] = 19041,
        ["20H1"] = 19041,
        ["20H2"] = 19042,
        ["21H1"] = 19043,
        ["21H2"] = 19044,
        ["22H2"] = 19045,
        ["Vibranium"] = 19041,
        ["Anniversary Update"] = 14393,
        ["Creators Update"] = 15063,
        ["Fall Creators Update"] = 16299,
        ["April 2018 Update"] = 17134,
        ["October 2018 Update"] = 17763,
    };

    private static readonly Dictionary<string, int> Windows11Builds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["21H2"] = 22000,
        ["22H2"] = 22621,
        ["23H2"] = 22631,
        ["24H2"] = 26100,
        ["25H2"] = 26200,
    };

    /// <summary>True when the row's products include a target that fits <paramref name="build"/>.</summary>
    public static bool AppliesTo(string products, int build) =>
        Targets(products).Any(t => t.IsWindows11
            ? build >= WindowsCatalogHelpers.FirstWindows11Build && t.MinBuild <= build
            : t.MinBuild <= build);

    /// <summary>
    /// The targets in words, oldest first per Windows generation: "Windows 10, version 1809 and later; Windows 11,
    /// version 22H2 and later". Empty when no Windows 10 or 11 client target is named.
    /// </summary>
    public static string Describe(IEnumerable<(bool IsWindows11, int MinBuild)> targets)
    {
        var parts = new List<string>(2);
        foreach (var group in targets.GroupBy(t => t.IsWindows11).OrderBy(g => g.Key))
        {
            var build = group.Min(t => t.MinBuild);
            var builds = group.Key ? Windows11Builds : Windows10Builds;
            var release = builds.FirstOrDefault(b => b.Value == build).Key;
            var name = group.Key ? "Windows 11" : "Windows 10";
            parts.Add(release is null || build == 10240 ? name : $"{name}, version {release} and later");
        }

        return string.Join("; ", parts);
    }

    /// <summary>The Windows client targets named in a products cell (S mode and Server are skipped).</summary>
    public static IReadOnlyList<(bool IsWindows11, int MinBuild)> Targets(string products)
    {
        var targets = new List<(bool, int)>();
        foreach (Match m in Windows11Regex().Matches(products))
        {
            if (!m.Groups["s"].Success && Windows11Builds.TryGetValue(m.Groups["rel"].Value, out var build))
            {
                targets.Add((true, build));
            }
        }

        foreach (Match m in Windows10Regex().Matches(products))
        {
            if (m.Groups["s"].Success)
            {
                continue;
            }

            var rel = m.Groups["rel"].Success ? m.Groups["rel"].Value : m.Groups["name"].Success ? m.Groups["name"].Value : null;
            if (rel is null)
            {
                targets.Add((false, 10240)); // "Windows 10 and later"
            }
            else if (Windows10Builds.TryGetValue(rel, out var build))
            {
                targets.Add((false, build));
            }
        }

        return targets;
    }

    // "Windows 11 Client, version 22H2 and later" and "Windows - Client, version 21H2 and later" (Windows 11).
    [GeneratedRegex(@"Windows (?:11|-) Client(?<s> S)?,? version (?<rel>\w+) and later", RegexOptions.IgnoreCase)]
    private static partial Regex Windows11Regex();

    // "Windows 10, version 1903 and later", "Windows 10 version 1803 and Later", "Windows 10, Vibranium and later",
    // "Windows 10 Fall Creators Update and Later", "Windows 10 and later". "Windows 10 S, ..." is S mode.
    [GeneratedRegex(
        @"Windows 10(?<s> S)?(?:,? version (?<rel>\w+)|, (?<rel>Vibranium)|,? (?<name>Fall Creators Update|Creators Update|Anniversary Update|April 2018 Update|October 2018 Update))? and later",
        RegexOptions.IgnoreCase)]
    private static partial Regex Windows10Regex();
}
