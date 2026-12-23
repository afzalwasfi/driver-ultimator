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

    /// <summary>The "&amp;REV_" part of the ID ("0010"), or null.</summary>
    public string? Revision { get; init; }
}

/// <summary>
/// Pure parsing and matching of an HP reference catalog
/// (https://hpia.hpcloud.hp.com/ref/{sysid}/{sysid}_64_{os}.{release}.cab, the XML inside).
/// </summary>
internal sealed class HpReferenceCatalog
{
    private static readonly char[] IdSeparators = [',', ';', ' '];

    private HpReferenceCatalog(
        IReadOnlyList<HpCatalogDevice> devices,
        IReadOnlyDictionary<string, HpSolution> solutions,
        IReadOnlyDictionary<string, IReadOnlySet<string>> successors,
        IReadOnlySet<string> retired)
    {
        Devices = devices;
        Solutions = solutions;
        Successors = successors;
        Retired = retired;
    }

    public IReadOnlyList<HpCatalogDevice> Devices { get; }

    public IReadOnlyDictionary<string, HpSolution> Solutions { get; }

    /// <summary>
    /// For each live SoftPaq that HP has replaced, the live SoftPaqs that replace it. HP keeps some replaced
    /// SoftPaqs in the live list (on 83B2, sp88383 next to sp91849, which names it in its Supersedes attribute),
    /// and the chain often runs through the Solutions-Superseded list.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> Successors { get; }

    /// <summary>
    /// Live SoftPaqs that are replaced and serve no catalog device line their replacements do not also serve.
    /// A replaced SoftPaq that is still the only one for some hardware (on 83B2, sp91849 for the older
    /// Synaptics touchpads) is kept.
    /// </summary>
    public IReadOnlySet<string> Retired { get; }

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
                Revision = RevisionOf(d.Id!),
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

        var successors = FindSuccessors(root, solutions);
        return new HpReferenceCatalog(devices, solutions, successors, FindRetired(devices, successors));
    }

    /// <summary>
    /// Follows the Supersedes attributes of both the live and the superseded list ("sp160309,sp157181" names
    /// two) from each live SoftPaq to the live SoftPaqs that replace it. HP's data has loops (on 8861, sp165553
    /// supersedes sp162877, which names sp165553 back), so a SoftPaq never counts as its own replacement.
    /// </summary>
    private static Dictionary<string, IReadOnlySet<string>> FindSuccessors(XElement root, IReadOnlyDictionary<string, HpSolution> solutions)
    {
        var newer = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var all = (root.Element("Solutions")?.Elements("UpdateInfo") ?? [])
            .Concat(root.Element("Solutions-Superseded")?.Elements("UpdateInfo") ?? []);
        foreach (var u in all)
        {
            var id = Text(u, "Id");
            var supersedes = ((string?)u.Attribute("Supersedes"))?.Split(IdSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
            foreach (var old in supersedes.Where(old => id is not null && !string.Equals(old, id, StringComparison.OrdinalIgnoreCase)))
            {
                if (!newer.TryGetValue(old, out var list))
                {
                    newer[old] = list = [];
                }

                list.Add(id!);
            }
        }

        var result = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in solutions.Keys)
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { id };
            var queue = new Queue<string>([id]);
            while (queue.TryDequeue(out var current))
            {
                foreach (var next in newer.GetValueOrDefault(current) ?? [])
                {
                    if (seen.Add(next))
                    {
                        if (solutions.ContainsKey(next))
                        {
                            found.Add(next);
                        }

                        queue.Enqueue(next);
                    }
                }
            }

            if (found.Count > 0)
            {
                result[id] = found;
            }
        }

        return result;
    }

    private static HashSet<string> FindRetired(IReadOnlyList<HpCatalogDevice> devices, IReadOnlyDictionary<string, IReadOnlySet<string>> successors)
    {
        var lines = devices
            .SelectMany(d => d.SolutionIds.Select(s => (Solution: s, Device: d.DeviceId.ToUpperInvariant())))
            .ToLookup(x => x.Solution, x => x.Device, StringComparer.OrdinalIgnoreCase);
        var retired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, newer) in successors)
        {
            var covered = newer.SelectMany(n => lines[n]).ToHashSet(StringComparer.Ordinal);
            if (lines[id].All(covered.Contains))
            {
                retired.Add(id);
            }
        }

        return retired;
    }

    /// <summary>
    /// One offer per (present device, matching SoftPaq). When some catalog lines match a device's SUBSYS
    /// exactly, only those are used; otherwise same-chip lines (the catalog often lists a sibling board's
    /// SUBSYS) and then prefix matches for ACPI/HID IDs. A line for another revision of the chip ranks below
    /// every line that fits the device's revision: HP gives the REV_0001 and REV_0010 Intel 8265 Bluetooth
    /// radios different drivers, and Realtek 8168 revisions different packages.
    /// </summary>
    public IReadOnlyList<DriverOffer> BuildOffers(IReadOnlyList<DeviceInfo> devices, string sourceId, string sourceName)
    {
        var offers = new List<DriverOffer>();
        foreach (var device in ParsedDevice.From(devices))
        {
            var revisions = device.Ids.Select(id => RevisionOf(id.Raw)).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var matches = Devices
                .Select(c => (Catalog: c, Rank: (
                    RevisionFits: c.Revision is null || revisions.Count == 0 || revisions.Contains(c.Revision),
                    Strength: HardwareIdMatcher.Match(c.DeviceId, c.Parsed, device))))
                .Where(m => m.Rank.Strength != MatchStrength.None)
                .ToList();
            if (matches.Count == 0)
            {
                continue;
            }

            var best = matches.Max(m => m.Rank);
            var perSolution = matches
                .Where(m => m.Rank == best)
                .SelectMany(m => m.Catalog.SolutionIds.Select(s => (SolutionId: s, m.Catalog)))
                .GroupBy(x => x.SolutionId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var matched = perSolution.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var group in perSolution)
            {
                // A SoftPaq HP has replaced is left out when its replacement fits this device too.
                if (!Solutions.TryGetValue(group.Key, out var solution) ||
                    (Successors.TryGetValue(group.Key, out var newer) && newer.Any(matched.Contains)))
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
    /// firmware per drive model, a Wi-Fi driver per chip), so each SoftPaq ID is its own package, unless it
    /// is <see cref="Retired"/>. The version shown is the SoftPaq version, since there is no installed
    /// driver to compare with.
    /// </summary>
    public IReadOnlyList<DriverOffer> AllOffers(string sourceId, string sourceName) =>
        Solutions.Values
            .Where(s => !Retired.Contains(s.Id))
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

    /// <summary>
    /// The revision in a hardware ID ("USB\VID_8087&amp;PID_0A2B&amp;REV_0010" gives "0010"), upper case. AMD audio
    /// IDs carry "&amp;DEVREV_0000", which is not a chip revision.
    /// </summary>
    internal static string? RevisionOf(string id)
    {
        var i = id.IndexOf("&REV_", StringComparison.OrdinalIgnoreCase);
        if (i < 0)
        {
            return null;
        }

        var start = i + 5;
        var end = start;
        while (end < id.Length && char.IsAsciiHexDigit(id[end]))
        {
            end++;
        }

        return end > start ? id[start..end].ToUpperInvariant() : null;
    }

    /// <summary>HP writes URLs without a scheme ("ftp.hp.com/pub/softpaq/..."); they are served over HTTPS.</summary>
    private static string WithScheme(string url) =>
        url.Contains("://", StringComparison.Ordinal) ? url.Trim() : "https://" + url.Trim();

    private static string? Text(XElement parent, string name)
    {
        var value = ((string?)parent.Element(name))?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
