using System.Globalization;
using System.Xml.Linq;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>One entry of a Lenovo model catalog: where the package descriptor lives and its SHA-256.</summary>
internal sealed record LenovoPackageRef(Uri Location, string Category, string? Sha256);

/// <summary>A Lenovo package descriptor (the per-package XML).</summary>
internal sealed record LenovoPackage(
    string Id,
    string Title,
    string Version,
    string? DriverVersion,
    IReadOnlyList<string> HardwareIds,
    string? ExtractCommand,
    string? InstallCommand,
    IReadOnlyList<int> InstallReturnCodes,
    string? InstallerName,
    string? InstallerSha256,
    long? InstallerSize,
    string? ReadmeName,
    DateOnly? ReleaseDate,
    Uri Location);

/// <summary>
/// Pure parsing of Lenovo's catalogs: https://download.lenovo.com/catalog/{MT}_Win10.xml (or _Win11.xml)
/// lists package descriptors, and each descriptor names the installer, its SHA-256 (the "CRC" element)
/// and the hardware IDs it is for.
/// </summary>
internal static class LenovoCatalog
{
    public static IReadOnlyList<LenovoPackageRef> ParseCatalog(XDocument doc) =>
        (doc.Root?.Elements("package") ?? [])
            .Select(p => (Location: WindowsCatalogHelpers.TryUri((string?)p.Element("location")), Element: p))
            .Where(p => p.Location is not null)
            .Select(p => new LenovoPackageRef(
                p.Location!,
                ((string?)p.Element.Element("category"))?.Trim() ?? string.Empty,
                NullIfEmpty(p.Element.Elements("checksum").FirstOrDefault(c => string.Equals((string?)c.Attribute("type"), "sha256", StringComparison.OrdinalIgnoreCase))?.Value)))
            .ToList();

    /// <summary>
    /// Reads a package descriptor. Hardware IDs come from DetectInstall/_Driver/HardwareID and from
    /// Dependencies _PnPID entries; IDs inside a &lt;Not&gt; block (installed-version checks) are ignored.
    /// </summary>
    public static LenovoPackage ParsePackage(XDocument doc, Uri location)
    {
        var root = doc.Root ?? throw new InvalidDataException($"The Lenovo package descriptor {location} is empty.");
        var detectDriver = root.Element("DetectInstall")?.Element("_Driver");

        var ids = new List<string>();
        ids.AddRange(detectDriver?.Elements("HardwareID").Select(e => e.Value.Trim()) ?? []);
        ids.AddRange(root.Element("Dependencies")?.Descendants("_PnPID")
            .Where(e => !e.Ancestors("Not").Any())
            .Select(e => e.Value.Trim()) ?? []);

        var installer = root.Element("Files")?.Element("Installer")?.Element("File");
        var readme = root.Element("Files")?.Element("Readme")?.Element("File");
        var install = root.Element("Install");

        return new LenovoPackage(
            (string?)root.Attribute("id") ?? (string?)root.Attribute("name") ?? location.Segments[^1],
            root.Element("Title")?.Elements("Desc").FirstOrDefault()?.Value.Trim() ?? (string?)root.Attribute("name") ?? "Lenovo package",
            ((string?)root.Attribute("version"))?.Trim() ?? string.Empty,
            NullIfEmpty(detectDriver?.Element("Version")?.Value.Trim().TrimEnd('^')),
            ids.Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            NullIfEmpty((string?)root.Element("ExtractCommand")),
            NullIfEmpty(install?.Elements("Cmdline").FirstOrDefault()?.Value),
            ParseCodes((string?)install?.Attribute("rc")),
            NullIfEmpty((string?)installer?.Element("Name")),
            NullIfEmpty((string?)installer?.Element("CRC")),
            long.TryParse((string?)installer?.Element("Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null,
            NullIfEmpty((string?)readme?.Element("Name")),
            WindowsCatalogHelpers.ParseDate((string?)root.Element("ReleaseDate"), "yyyy-MM-dd"),
            location);
    }

    /// <summary>The present devices a package is for (prefix match, case-insensitive).</summary>
    public static IEnumerable<ParsedDevice> MatchingDevices(LenovoPackage package, IReadOnlyList<ParsedDevice> devices) =>
        devices.Where(d => package.HardwareIds.Any(id => HardwareIdMatcher.AnyPrefix(id, d)));

    public static DriverOffer? ToOffer(LenovoPackage p, string category, string instanceId, string sourceId, string sourceName)
    {
        if (p.InstallerName is null || string.IsNullOrWhiteSpace(p.Version))
        {
            return null;
        }

        // Installer and readme sit next to the descriptor: .../mobiles/n2hdr35w_2_.xml -> .../mobiles/n2hdr35w.exe
        var url = new Uri(p.Location, p.InstallerName);
        var success = p.InstallReturnCodes.Where(c => c is not (3010 or 1641)).ToList();
        var reboot = p.InstallReturnCodes.Where(c => c is 3010 or 1641).ToList();
        return new DriverOffer
        {
            SourceId = sourceId,
            SourceName = sourceName,
            Title = p.Title,
            Version = p.Version,
            ComparableVersion = p.DriverVersion,
            ReleaseDate = p.ReleaseDate,
            DeviceInstanceId = instanceId,
            Category = string.IsNullOrWhiteSpace(category) ? "Driver" : category,
            Description = $"Lenovo package {p.Id}",
            IsFirmware = WindowsCatalogHelpers.LooksLikeFirmware(category),
            Download = new DownloadSpec
            {
                Url = url,
                FileName = WindowsHttp.FileNameOf(url),
                Sha256 = p.InstallerSha256,
                SizeBytes = p.InstallerSize,
                ExpectedSigner = LenovoCatalogSource.Signer,
            },
            Install = new InstallSpec
            {
                Method = InstallMethod.LenovoPackage,
                ExtractCommand = p.ExtractCommand,
                Arguments = p.InstallCommand,
                SuccessExitCodes = success.Count > 0 ? success : [0],
                RebootExitCodes = reboot.Count > 0 ? reboot : [3010],
            },
            DetailsUrl = p.ReadmeName is null ? null : new Uri(p.Location, p.ReadmeName),
        };
    }

    private static IReadOnlyList<int> ParseCodes(string? rc) =>
        (rc ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? (int?)n : null)
            .Where(n => n is not null)
            .Select(n => n!.Value)
            .ToList();

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
