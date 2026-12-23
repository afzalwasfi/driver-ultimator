using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Versioning;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>One entry of a Lenovo model catalog: where the package descriptor lives and its SHA-256.</summary>
internal sealed record LenovoPackageRef(Uri Location, string Category, string? Sha256);

/// <summary>One DetectInstall/_Driver block: the hardware IDs it covers and the driver version it installs.</summary>
internal sealed record LenovoDriverBlock(IReadOnlyList<string> HardwareIds, string? Version);

/// <summary>A Lenovo package descriptor (the per-package XML).</summary>
/// <param name="DriverBlocks">Every _Driver block under DetectInstall (about one in six real descriptors nests several under And/Or).</param>
/// <param name="HardwareIds">All IDs from the driver blocks plus Dependencies _PnPID entries.</param>
/// <param name="PackageType">Lenovo's package type: 1 application, 2 driver, 3 BIOS, 4 firmware.</param>
/// <param name="RebootType">Lenovo's reboot type: 0 none, 1 the package restarts the PC itself, 3 a restart is needed,
/// 4 the package shuts the PC down itself, 5 the PC must restart straight after.</param>
/// <param name="Dependencies">The descriptor's Dependencies rules, evaluated by <see cref="LenovoCatalog.Applies"/>.</param>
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
    Uri Location,
    int? PackageType = null,
    int? RebootType = null,
    XElement? Dependencies = null);

/// <summary>
/// What a package's Dependencies are checked against. A null member is unknown, and a rule that needs it
/// neither passes nor fails a package.
/// </summary>
/// <param name="IsWindows11">Windows 11 (true) or Windows 10 (false).</param>
/// <param name="Build">The Windows build number, e.g. 26100.</param>
/// <param name="Devices">Every present device, so a missing _PnPID means the device is not there.</param>
internal sealed record LenovoTarget(bool? IsWindows11, int? Build, IReadOnlyList<ParsedDevice>? Devices);

/// <summary>
/// Pure parsing of Lenovo's catalogs: https://download.lenovo.com/catalog/{MT}_Win10.xml (or _Win11.xml)
/// lists package descriptors, and each descriptor names the installer, its SHA-256 (the "CRC" element)
/// and the hardware IDs it is for.
/// </summary>
internal static partial class LenovoCatalog
{
    /// <summary>Lenovo's PackageType for BIOS updates.</summary>
    public const int BiosPackage = 3;

    /// <summary>Lenovo's PackageType for firmware updates.</summary>
    public const int FirmwarePackage = 4;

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

        var dependencies = root.Element("Dependencies");
        var ids = new List<string>();
        ids.AddRange(blocks.SelectMany(b => b.HardwareIds));
        ids.AddRange(dependencies?.Descendants("_PnPID")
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
            location,
            ParseInt((string?)root.Element("PackageType")?.Attribute("type")),
            ParseInt((string?)root.Element("Reboot")?.Attribute("type")),
            dependencies);
    }

    /// <summary>
    /// The present devices a package installs a driver for: those a DetectInstall _Driver block names. A device
    /// that only appears in the Dependencies is something the package needs (the IR camera a camera firmware
    /// tool flashes, the Intel GPU next to an NVIDIA one), not a device whose driver it replaces.
    /// </summary>
    public static IEnumerable<ParsedDevice> MatchingDevices(LenovoPackage package, IReadOnlyList<ParsedDevice> devices) =>
        devices.Where(d => package.DriverBlocks.Any(b => b.HardwareIds.Any(id => IdMatches(id, d))));

    /// <summary>
    /// Lenovo's hardware ID test: the ID may sit anywhere in one of the device's IDs, but only on whole parts,
    /// so the bus-less "VEN_10EC&amp;DEV_0257" Lenovo uses for Realtek codecs matches
    /// "HDAUDIO\FUNC_01&amp;VEN_10EC&amp;DEV_0257&amp;SUBSYS_17AA225D" while "DEV_025" matches nothing.
    /// A leading "*" ("*LEN0268") also matches the ID without it ("ACPI\LEN0268").
    /// </summary>
    public static bool IdMatches(string lenovoId, ParsedDevice device) =>
        device.Ids.Any(id => IdMatches(lenovoId, id.Raw));

    internal static bool IdMatches(string lenovoId, string deviceId)
    {
        var id = lenovoId.Trim();
        if (id.Length == 0)
        {
            return false;
        }

        return ContainsWholeParts(deviceId, id) || (id.Length > 1 && id[0] == '*' && ContainsWholeParts(deviceId, id[1..]));
    }

    /// <summary>
    /// Evaluates the package's Dependencies against <paramref name="target"/>: false only when a rule that can be
    /// checked rules the package out (wrong Windows release or build, a required device missing, an excluded
    /// device present). Rules that cannot be checked here (BIOS level, installed drivers, Lenovo's own detection
    /// programs) count as unknown, so And/Or/Not are evaluated with three values and unknown never excludes.
    /// </summary>
    public static bool? Applies(LenovoPackage package, LenovoTarget target) =>
        package.Dependencies is null ? true : All(package.Dependencies.Elements(), target);

    /// <summary>The driver version the package's blocks name for each hardware ID (the newest when several do).</summary>
    public static IReadOnlyDictionary<string, DriverVersion?> DriverVersionsById(LenovoPackage package)
    {
        var result = new Dictionary<string, DriverVersion?>(StringComparer.OrdinalIgnoreCase);
        foreach (var block in package.DriverBlocks)
        {
            var version = DriverVersion.ParseOrNull(block.Version);
            foreach (var id in block.HardwareIds)
            {
                if (!result.TryGetValue(id, out var known) || WindowsCatalogHelpers.CompareVersions(version, known) > 0)
                {
                    result[id] = version;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// The Windows builds the package's _WindowsBuildVersion rules allow ("19045" gives 19045 to 19045, "17763^"
    /// 17763 onwards); empty when it has no such rule or one that cannot be read. Many older packages are limited
    /// to their Windows release by one of Lenovo's detection programs instead, so empty means unknown, not "any".
    /// </summary>
    public static IReadOnlyList<(int First, int Last)> BuildRanges(LenovoPackage package)
    {
        var ranges = package.Dependencies?.Descendants("_WindowsBuildVersion")
            .Where(e => !e.Ancestors("Not").Any())
            .SelectMany(e => e.Elements("Version"))
            .Select(v => ParseBuildRange(v.Value))
            .ToList() ?? [];
        return ranges.Any(r => r is null) ? [] : ranges.Select(r => r!.Value).ToList();
    }

    /// <summary>
    /// The driver version the package installs for this device: from the _Driver block whose IDs match it
    /// (the newest if several do), else from the only block's version, else null.
    /// </summary>
    public static string? DriverVersionFor(LenovoPackage package, ParsedDevice device)
    {
        var matching = package.DriverBlocks
            .Where(b => b.Version is not null && b.HardwareIds.Any(id => IdMatches(id, device)))
            .Select(b => b.Version!)
            .ToList();
        if (matching.Count == 0)
        {
            return SingleDriverVersion(package);
        }

        return matching
            .OrderByDescending(DriverVersion.ParseOrNull, Comparer<DriverVersion?>.Create(WindowsCatalogHelpers.CompareVersions))
            .First();
    }

    /// <summary>The driver version all of the package's _Driver blocks agree on, or null when they differ or name none.</summary>
    public static string? SingleDriverVersion(LenovoPackage package)
    {
        var versions = package.DriverBlocks.Select(b => b.Version).Where(v => v is not null).Distinct(StringComparer.Ordinal).ToList();
        return versions.Count == 1 ? versions[0] : null;
    }

    /// <summary>
    /// BIOS and firmware are never pre-selected. Lenovo's PackageType says so for most; the category or title
    /// catches the rest, since Lenovo files many firmware tools under device categories ("Intel Management
    /// Engine Firmware" under chipset, "USB Hub FW Utility" under docking).
    /// </summary>
    public static bool IsFirmware(LenovoPackage package, string? category) =>
        package.PackageType is BiosPackage or FirmwarePackage ||
        WindowsCatalogHelpers.LooksLikeFirmware(category) ||
        TitleSaysFirmware(package.Title);

    /// <summary>"Firmware", "BIOS", "UEFI", or a "FW", "NVM" or "EC" (embedded controller) word in a title.</summary>
    public static bool TitleSaysFirmware(string title) =>
        WindowsCatalogHelpers.LooksLikeFirmware(title) || FirmwareWordRegex().IsMatch(title);

    /// <summary>True when the package restarts or shuts down the PC by itself (reboot types 1, 4 and 5).</summary>
    public static bool RestartsByItself(LenovoPackage package) => package.RebootType is 1 or 4 or 5;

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
        if (reboot.Count == 0)
        {
            reboot.Add(3010);
        }

        // Reboot type 3 (and the types where the package or System Update restarts the PC) means every successful
        // install needs a restart, even when the silent installer exits with 0.
        if (p.RebootType is 1 or 3 or 4 or 5)
        {
            reboot = [.. reboot.Union(success).Append(0).Distinct().Order()];
        }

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
            Description = p.RebootType switch
            {
                1 or 5 => $"Lenovo package {p.Id}. It restarts the PC as soon as it finishes.",
                4 => $"Lenovo package {p.Id}. It shuts the PC down as soon as it finishes.",
                _ => $"Lenovo package {p.Id}",
            },
            IsFirmware = IsFirmware(p, category),
            MayRequireReboot = p.RebootType is not 0,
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
                RebootExitCodes = reboot,
            },
            DetailsUrl = p.ReadmeName is null ? null : new Uri(p.Location, p.ReadmeName),
        };
    }

    private static bool? Evaluate(XElement rule, LenovoTarget target) => rule.Name.LocalName switch
    {
        "And" => All(rule.Elements(), target),
        "Or" => Any(rule.Elements(), target),
        "Not" => All(rule.Elements(), target) is { } inner ? !inner : null,
        "_OS" => OsMatches(rule, target),
        "_WindowsBuildVersion" => BuildMatches(rule, target),
        "_PnPID" => PnpIdPresent(rule, target),
        _ => null,
    };

    private static bool? All(IEnumerable<XElement> rules, LenovoTarget target)
    {
        var result = (bool?)true;
        foreach (var rule in rules)
        {
            var value = Evaluate(rule, target);
            if (value == false)
            {
                return false;
            }

            if (value is null)
            {
                result = null;
            }
        }

        return result;
    }

    private static bool? Any(IEnumerable<XElement> rules, LenovoTarget target)
    {
        var result = (bool?)false;
        var any = false;
        foreach (var rule in rules)
        {
            any = true;
            var value = Evaluate(rule, target);
            if (value == true)
            {
                return true;
            }

            if (value is null)
            {
                result = null;
            }
        }

        return any ? result : null;
    }

    /// <summary>"WIN10", "WIN10-PRO.*" and so on for Windows 10; "WIN11..." for Windows 11.</summary>
    private static bool? OsMatches(XElement rule, LenovoTarget target)
    {
        if (target.IsWindows11 is not { } win11)
        {
            return null;
        }

        var wanted = win11 ? "WIN11" : "WIN10";
        return rule.Elements("OS")
            .Select(o => o.Value.Trim())
            .Any(os => os.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
                       (os.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) && os[wanted.Length] is '-' or '.'));
    }

    private static bool? BuildMatches(XElement rule, LenovoTarget target)
    {
        if (target.Build is not { } build)
        {
            return null;
        }

        var result = (bool?)false;
        foreach (var range in rule.Elements("Version").Select(v => ParseBuildRange(v.Value)))
        {
            if (range is not { } r)
            {
                result = null;
            }
            else if (build >= r.First && build <= r.Last)
            {
                return true;
            }
        }

        return result;
    }

    /// <summary>"17763^" 17763 or later, "^22631" up to 22631, "19041^19042" from one to the other, "19045" exactly.</summary>
    private static (int First, int Last)? ParseBuildRange(string text)
    {
        var parts = text.Trim().Split('^');
        if (parts.Length > 2)
        {
            return null;
        }

        int? Parse(string s) => int.TryParse(s.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        if (parts.Length == 1)
        {
            return Parse(parts[0]) is { } exact ? (exact, exact) : null;
        }

        var first = parts[0].Trim().Length == 0 ? 0 : Parse(parts[0]);
        var last = parts[1].Trim().Length == 0 ? int.MaxValue : Parse(parts[1]);
        return first is null || last is null ? null : (first.Value, last.Value);
    }

    private static bool? PnpIdPresent(XElement rule, LenovoTarget target) =>
        target.Devices is not { } devices ? null : devices.Any(d => IdMatches(rule.Value, d));

    /// <summary>True when <paramref name="part"/> occurs in <paramref name="text"/> starting and ending on ID part boundaries.</summary>
    private static bool ContainsWholeParts(string text, string part)
    {
        for (var i = text.IndexOf(part, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(part, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = i + part.Length;
            var startsOnBoundary = i == 0 || text[i - 1] is '\\' or '&';
            var endsOnBoundary = end == text.Length || text[end] is '\\' or '&' || part[^1] is '\\' or '&';
            if (startsOnBoundary && endsOnBoundary)
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<int> ParseCodes(string? rc) =>
        (rc ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? (int?)n : null)
            .Where(n => n is not null)
            .Select(n => n!.Value)
            .ToList();

    private static int? ParseInt(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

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

    [GeneratedRegex(@"\b(FW|UEFI|NVM|EC)\b")]
    private static partial Regex FirmwareWordRegex();
}
