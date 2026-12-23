using System.Globalization;
using System.Xml.Linq;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>One Windows release HP publishes a reference catalog for.</summary>
/// <param name="IsWindows11">From the platform list's IsWindows11 flag (OSVersion says 10.0 for both).</param>
/// <param name="ReleaseFileName">OSReleaseIdFilename, e.g. "22H2" or "2009" (the file name for 20H2).</param>
/// <param name="ReleaseDisplay">OSReleaseIdDisplay, e.g. "22H2" or "20H2".</param>
/// <param name="Build">OSBuildId, e.g. 19045.</param>
internal sealed record HpOsRelease(bool IsWindows11, string ReleaseFileName, string ReleaseDisplay, int Build);

/// <summary>
/// Pure parsing of HP's platformList (https://hpia.hpcloud.hp.com/ref/platformList.cab), which lists
/// every platform (keyed by baseboard SystemID) and the Windows releases it has a reference catalog for.
/// </summary>
internal static class HpPlatformList
{
    /// <summary>
    /// The 64-bit Windows releases listed for <paramref name="systemId"/> (case-insensitive), or an empty list
    /// when HP does not know the platform.
    /// </summary>
    public static IReadOnlyList<HpOsRelease> ReleasesFor(XDocument platformList, string systemId)
    {
        var releases = new List<HpOsRelease>();
        foreach (var platform in platformList.Root?.Elements("Platform") ?? [])
        {
            var id = (string?)platform.Element("SystemID");
            if (string.Equals(id?.Trim(), systemId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                releases.AddRange(ReleasesOf(platform));
            }
        }

        return releases;
    }

    /// <summary>The 64-bit Windows releases listed in one <c>Platform</c> element, in the order HP lists them.</summary>
    public static IReadOnlyList<HpOsRelease> ReleasesOf(XElement platform)
    {
        var releases = new List<HpOsRelease>();
        foreach (var os in platform.Elements("OS"))
        {
            if (!string.Equals(((string?)os.Element("OSArchitecture"))?.Trim(), "64", StringComparison.Ordinal))
            {
                continue;
            }

            var file = ((string?)os.Element("OSReleaseIdFilename"))?.Trim();
            if (string.IsNullOrEmpty(file) ||
                !int.TryParse((string?)os.Element("OSBuildId"), NumberStyles.None, CultureInfo.InvariantCulture, out var build))
            {
                continue;
            }

            releases.Add(new HpOsRelease(
                string.Equals(((string?)os.Element("IsWindows11"))?.Trim(), "true", StringComparison.OrdinalIgnoreCase),
                file,
                ((string?)os.Element("OSReleaseIdDisplay"))?.Trim() ?? file,
                build));
        }

        return releases;
    }

    /// <summary>
    /// Picks the release to use: the same Windows generation (11 when the build is 22000 or later) whose
    /// display version equals <paramref name="displayVersion"/>; otherwise the closest release whose build is
    /// at or below <paramref name="build"/>; otherwise the oldest newer release on the same code base (see
    /// <see cref="CodeBase"/>). A Windows 11 machine whose platform has no Windows 11 catalog falls back to the
    /// newest Windows 10 one. Returns null when nothing fits.
    /// </summary>
    public static HpOsRelease? Select(IReadOnlyList<HpOsRelease> releases, int build, string? displayVersion)
    {
        var wantWindows11 = build >= WindowsCatalogHelpers.FirstWindows11Build;
        var family = releases.Where(r => r.IsWindows11 == wantWindows11).ToList();
        if (family.Count == 0 && wantWindows11)
        {
            return releases.Where(r => !r.IsWindows11).OrderByDescending(r => r.Build).FirstOrDefault();
        }

        if (!string.IsNullOrWhiteSpace(displayVersion))
        {
            var exact = family
                .Where(r => string.Equals(r.ReleaseDisplay, displayVersion.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => Math.Abs(r.Build - build))
                .FirstOrDefault();
            if (exact is not null)
            {
                return exact;
            }
        }

        return family.Where(r => r.Build <= build).OrderByDescending(r => r.Build).FirstOrDefault()
            ?? family.Where(r => r.Build > build && CodeBase(r.Build) == CodeBase(build)).OrderBy(r => r.Build).FirstOrDefault();
    }

    /// <summary>
    /// The first build of the code base <paramref name="build"/> belongs to. Windows 10 2004 to 22H2
    /// (19041-19045), Windows 11 22H2 and 23H2 (22621, 22631) and 24H2 and 25H2 (26100, 26200) are
    /// enablement packages on one code base each, so a catalog for one fits the others. HP lists only 22H2 for
    /// 56 of its platforms' Windows 10 releases, which left 21H2 machines (LTSC 2021 among them) with nothing.
    /// </summary>
    internal static int CodeBase(int build) => build switch
    {
        >= 19041 and <= 19045 => 19041,
        >= 22621 and <= 22631 => 22621,
        >= 26100 and <= 26200 => 26100,
        _ => build,
    };

    /// <summary>
    /// Reference catalog address. Verified against HP's server: everything must be lower case
    /// ("83B2_64_10.0.22H2.cab" is a 404) and Windows 11 uses "11.0", for example
    /// https://hpia.hpcloud.hp.com/ref/83b2/83b2_64_11.0.22h2.cab and .../83b2_64_10.0.2009.cab for 20H2.
    /// </summary>
    public static Uri ReferenceUrl(string systemId, HpOsRelease release)
    {
        var id = systemId.Trim().ToLowerInvariant();
        var os = release.IsWindows11 ? "11.0" : "10.0";
        var rel = release.ReleaseFileName.ToLowerInvariant();
        return new Uri($"https://hpia.hpcloud.hp.com/ref/{id}/{id}_64_{os}.{rel}.cab");
    }
}
