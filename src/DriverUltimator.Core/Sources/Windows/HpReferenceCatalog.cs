using System.Globalization;
using System.Xml.Linq;
using DriverUltimator.Core.Matching;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Versioning;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>A SoftPaq from the reference catalog's Solutions list.</summary>
internal sealed record HpSolution(
    string Id,
    string Name,
    string Category,
    string Version,
    string? Url,
    string? ReleaseNotesUrl,
    string? Sha256,
    long? Size,
    string? SilentInstall,
    DateOnly? DateReleased);

/// <summary>A device line from the reference catalog, pointing at one or more SoftPaqs.</summary>
internal sealed record HpCatalogDevice(string DeviceId, HardwareId? Parsed, string? DriverVersion, IReadOnlyList<string> SolutionIds)
{
    /// <summary>The driver's INF date, written "MM/dd/yyyy" in the catalog.</summary>
    public DateOnly? DriverDate { get; init; }
}

/// <summary>
/// Pure parsing and matching of an HP reference catalog
/// (https://hpia.hpcloud.hp.com/ref/{sysid}/{sysid}_64_{os}.{release}.cab, the XML inside).
/// </summary>
internal sealed class HpReferenceCatalog
{
    private HpReferenceCatalog(IReadOnlyList<HpCatalogDevice> devices, IReadOnlyDictionary<string, HpSolution> solutions)
    {
        Devices = devices;
        Solutions = solutions;
    }

    public IReadOnlyList<HpCatalogDevice> Devices { get; }

    public IReadOnlyDictionary<string, HpSolution> Solutions { get; }

    public static HpReferenceCatalog Parse(XDocument doc)
    {
        var root = doc.Root ?? throw new InvalidDataException("The HP reference catalog is empty.");
        var devices = root.Element("Devices")?.Elements("Device")
            .Select(d => (Id: ((string?)d.Element("DeviceId"))?.Trim(), Element: d))
            .Where(d => !string.IsNullOrEmpty(d.Id))
            .Select(d => new HpCatalogDevice(
                d.Id!,
                HardwareId.TryParse(d.Id),
                ((string?)d.Element.Element("DriverVersion"))?.Trim(),
                d.Element.Element("Solutions")?.Elements("UpdateInfo")
                    .Select(u => (string?)u.Attribute("IdRef"))
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id!.Trim())
                    .ToList() ?? [])
            {
                DriverDate = WindowsCatalogHelpers.ParseDate(((string?)d.Element.Element("DriverDate"))?.Trim(), "MM/dd/yyyy", "M/d/yyyy"),
            })
            .Where(d => d.SolutionIds.Count > 0)
            .ToList() ?? [];

        // Only the live "Solutions" list; "Solutions-Superseded" holds replaced SoftPaqs.
        var solutions = new Dictionary<string, HpSolution>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in root.Element("Solutions")?.Elements("UpdateInfo") ?? [])
        {
            var id = ((string?)u.Element("Id"))?.Trim();
            if (string.IsNullOrEmpty(id))
            {
                continue;
            }

            solutions[id] = new HpSolution(
                id,
                Text(u, "Name") ?? id,
                Text(u, "Category") ?? string.Empty,
                Text(u, "Version") ?? string.Empty,
                Text(u, "Url"),
                Text(u, "ReleaseNotesUrl"),
                Text(u, "SHA256"),
                long.TryParse(Text(u, "Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null,
                Text(u, "SilentInstall"),
                WindowsCatalogHelpers.ParseDate(Text(u, "DateReleased"), "yyyy-MM-dd"));
        }

        return new HpReferenceCatalog(devices, solutions);
    }

    /// <summary>
    /// One offer per (present device, matching SoftPaq). When some catalog lines match a device's SUBSYS
    /// exactly, only those are used; otherwise same-chip lines (the catalog often lists a sibling board's
    /// SUBSYS) and then prefix matches for ACPI/HID IDs.
    /// </summary>
    public IReadOnlyList<DriverOffer> BuildOffers(IReadOnlyList<DeviceInfo> devices, string sourceId, string sourceName)
    {
        var offers = new List<DriverOffer>();
        foreach (var device in ParsedDevice.From(devices))
        {
            var matches = Devices
                .Select(c => (Catalog: c, Strength: HardwareIdMatcher.Match(c.DeviceId, c.Parsed, device)))
                .Where(m => m.Strength != MatchStrength.None)
                .ToList();
            if (matches.Count == 0)
            {
                continue;
            }

            var best = matches.Max(m => m.Strength);
            var perSolution = matches
                .Where(m => m.Strength == best)
                .SelectMany(m => m.Catalog.SolutionIds.Select(s => (SolutionId: s, m.Catalog)))
                .GroupBy(x => x.SolutionId, StringComparer.OrdinalIgnoreCase);

            foreach (var group in perSolution)
            {
                if (!Solutions.TryGetValue(group.Key, out var solution))
                {
                    continue;
                }

                // Take the version and date from the same catalog line so they describe one driver.
                var line = group
                    .Select(x => x.Catalog)
                    .Where(c => !string.IsNullOrWhiteSpace(c.DriverVersion))
                    .OrderByDescending(c => DriverVersion.ParseOrNull(c.DriverVersion), Comparer<DriverVersion?>.Create(WindowsCatalogHelpers.CompareVersions))
                    .FirstOrDefault();
                var offer = ToOffer(solution, line?.DriverVersion, line?.DriverDate, device.Device.InstanceId, sourceId, sourceName);
                if (offer is not null)
                {
                    offers.Add(offer);
                }
            }
        }

        return offers;
    }

    /// <summary>
    /// Every SoftPaq in the live Solutions list as a standalone offer (no device), ordered by category and
    /// title. HP gives several live SoftPaqs the same name when they serve different hardware (an SSD
    /// firmware per drive model, a Wi-Fi driver per chip), so each SoftPaq ID is its own package. The
    /// version shown is the SoftPaq version, since there is no installed driver to compare with.
    /// </summary>
    public IReadOnlyList<DriverOffer> AllOffers(string sourceId, string sourceName) =>
        Solutions.Values
            .Select(s => ToOffer(s, null, null, null, sourceId, sourceName))
            .OfType<DriverOffer>()
            .OrderBy(o => o.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(o => o.Title, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(o => o.ReleaseDate)
            .ToList();

    /// <summary>"Driver - Graphics" becomes "Graphics"; other categories are kept as HP wrote them.</summary>
    public static string NormalizeCategory(string category)
    {
        const string prefix = "Driver - ";
        var trimmed = category.Trim();
        if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[prefix.Length..].Trim();
        }

        return trimmed.Length == 0 ? "Driver" : trimmed;
    }

    private static DriverOffer? ToOffer(HpSolution s, string? driverVersion, DateOnly? driverDate, string? instanceId, string sourceId, string sourceName)
    {
        if (string.IsNullOrWhiteSpace(s.Url) || string.IsNullOrWhiteSpace(s.Version) ||
            !Uri.TryCreate(WithScheme(s.Url), UriKind.Absolute, out var url))
        {
            return null;
        }

        var category = NormalizeCategory(s.Category);

        // HP's package version ("RTK20296.SPS50863", "8.10.46.337") is not always the version of the
        // driver it installs. Show and compare the driver version when the catalog gives one, so the
        // user sees the same kind of number as their installed driver.
        var hasDriverVersion = DriverVersion.ParseOrNull(driverVersion) is not null;
        var packageNote = hasDriverVersion && !string.Equals(driverVersion, s.Version, StringComparison.OrdinalIgnoreCase)
            ? $"HP SoftPaq {s.Id}, package version {s.Version}"
            : $"HP SoftPaq {s.Id}";
        return new DriverOffer
        {
            SourceId = sourceId,
            SourceName = sourceName,
            Title = s.Name,
            Version = hasDriverVersion ? driverVersion! : s.Version,
            ComparableVersion = hasDriverVersion ? driverVersion : null,
            ReleaseDate = s.DateReleased,
            DriverDate = hasDriverVersion ? driverDate : null,
            DeviceInstanceId = instanceId,
            Category = category,
            Description = packageNote,
            IsFirmware = IsFirmware(s),
            Download = new DownloadSpec
            {
                Url = url,
                FileName = WindowsHttp.FileNameOf(url),
                Sha256 = string.IsNullOrWhiteSpace(s.Sha256) ? null : s.Sha256,
                SizeBytes = s.Size,
                ExpectedSigner = HpCatalogSource.Signer,
            },
            Install = new InstallSpec
            {
                Method = InstallMethod.HpSoftPaq,
                Arguments = s.SilentInstall,
            },
            DetailsUrl = string.IsNullOrWhiteSpace(s.ReleaseNotesUrl) ? null : WindowsCatalogHelpers.TryUri(WithScheme(s.ReleaseNotesUrl)),
        };
    }

    /// <summary>
    /// BIOS and firmware categories, and any SoftPaq whose name says it is firmware. HP files TPM firmware under
    /// "Software - Security" and the ELAN fingerprint firmware flasher under a driver category, and both must
    /// never be pre-selected.
    /// </summary>
    internal static bool IsFirmware(HpSolution s) =>
        WindowsCatalogHelpers.LooksLikeFirmware(s.Category) || s.Name.Contains("Firmware", StringComparison.OrdinalIgnoreCase);

    /// <summary>HP writes URLs without a scheme ("ftp.hp.com/pub/softpaq/..."); they are served over HTTPS.</summary>
    private static string WithScheme(string url) =>
        url.Contains("://", StringComparison.Ordinal) ? url.Trim() : "https://" + url.Trim();

    private static string? Text(XElement parent, string name)
    {
        var value = ((string?)parent.Element(name))?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
