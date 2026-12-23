using System.Globalization;
using System.Xml.Linq;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>One entry of a Lenovo model catalog: where the package descriptor lives and its SHA-256.</summary>
internal sealed record LenovoPackageRef(Uri Location, string Category, string? Sha256);

/// <summary>One DetectInstall/_Driver block: the hardware IDs it covers and the driver version it installs.</summary>
internal sealed record LenovoDriverBlock(IReadOnlyList<string> HardwareIds, string? Version);

/// <summary>A Lenovo package descriptor (the per-package XML).</summary>
/// <param name="DriverBlocks">Every _Driver block under DetectInstall (about one in six real descriptors nests several under And/Or).</param>
/// <param name="HardwareIds">All IDs from the driver blocks plus Dependencies _PnPID entries.</param>
internal sealed record LenovoPackage(
    string Id,
    string Title,
    string Version,
    IReadOnlyList<LenovoDriverBlock> DriverBlocks,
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
    /// Reads a package descriptor. Hardware IDs come from every DetectInstall _Driver block (directly or nested
    /// in And/Or) and from Dependencies _PnPID entries; anything inside a &lt;Not&gt; block (installed-version
    /// checks) is ignored. The "^" Lenovo appends to versions ("30.0.101.1338^" = this or newer) is dropped.
    /// </summary>
    public static LenovoPackage ParsePackage(XDocument doc, Uri location)
    {
        var root = doc.Root ?? throw new InvalidDataException($"The Lenovo package descriptor {location} is empty.");
        var blocks = root.Element("DetectInstall")?.Descendants("_Driver")
            .Where(d => !d.Ancestors("Not").Any())
            .Select(d => new LenovoDriverBlock(
                d.Elements("HardwareID").Select(e => e.Value.Trim()).Where(v => v.Length > 0).ToList(),
                CleanVersion(d.Element("Version")?.Value)))
            .Where(b => b.HardwareIds.Count > 0)
            .ToList() ?? [];

        var ids = new List<string>();
        ids.AddRange(blocks.SelectMany(b => b.HardwareIds));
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
            blocks,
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

    /// <summary>
    /// The driver version the package installs for this device: from the _Driver block whose IDs match it
    /// (the newest if several do), else from the only block's version, else null.
    /// </summary>
    public static string? DriverVersionFor(LenovoPackage package, ParsedDevice device)
    {
        var matching = package.DriverBlocks
            .Where(b => b.Version is not null && b.HardwareIds.Any(id => HardwareIdMatcher.AnyPrefix(id, device)))
            .Select(b => b.Version!)
            .ToList();
        if (matching.Count == 0)
        {
            return SingleDriverVersion(package);
        }

        return matching
            .OrderByDescending(Versioning.DriverVersion.ParseOrNull, Comparer<Versioning.DriverVersion?>.Create(WindowsCatalogHelpers.CompareVersions))
            .First();
    }

    /// <summary>The driver version all of the package's _Driver blocks agree on, or null when they differ or name none.</summary>
    public static string? SingleDriverVersion(LenovoPackage package)
    {
        var versions = package.DriverBlocks.Select(b => b.Version).Where(v => v is not null).Distinct(StringComparer.Ordinal).ToList();
        return versions.Count == 1 ? versions[0] : null;
    }

    /// <summary>The offer for a package found for a present device.</summary>
    public static DriverOffer? ToOffer(LenovoPackage p, string category, ParsedDevice device, string sourceId, string sourceName) =>
        ToOffer(p, category, device.Device.InstanceId, DriverVersionFor(p, device), sourceId, sourceName);

    /// <summary>
    /// The offer for a package on its own, not tied to a present device (listing every driver of a model):
    /// no device instance ID, and the comparable version only when all its driver blocks agree on one.
    /// </summary>
    public static DriverOffer? ToOffer(LenovoPackage p, string category, string sourceId, string sourceName) =>
        ToOffer(p, category, null, SingleDriverVersion(p), sourceId, sourceName);

    private static DriverOffer? ToOffer(LenovoPackage p, string category, string? deviceInstanceId, string? comparableVersion, string sourceId, string sourceName)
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
            ComparableVersion = comparableVersion,
            ReleaseDate = p.ReleaseDate,
            DeviceInstanceId = deviceInstanceId,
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

    /// <summary>"30.0.101.1338^" and the odd "6.0.9679.1^10.0" both mean the part before the caret.</summary>
    private static string? CleanVersion(string? version)
    {
        var v = version?.Trim();
        if (string.IsNullOrEmpty(v))
        {
            return null;
        }

        var caret = v.IndexOf('^', StringComparison.Ordinal);
        return NullIfEmpty(caret >= 0 ? v[..caret] : v);
    }
}
