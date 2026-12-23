using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;
using DriverUltimator.Core.Matching;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>Where a model's catalog cab lives, from CatalogIndexPC.</summary>
internal sealed record DellModelCatalogRef(string Path, string? Sha256, string? Name);

internal sealed record DellPciInfo(string VendorId, string DeviceId, string? SubVendorId, string? SubDeviceId);

internal sealed record DellPnpInfo(string PnpId, string ProductId);

internal sealed record DellOs(string OsCode, string Arch, string MajorVersion, string Display);

/// <summary>One SoftwareComponent of a Dell model catalog.</summary>
internal sealed record DellComponent(
    string ReleaseId,
    string Name,
    string ComponentType,
    string Category,
    string VendorVersion,
    DateOnly? ReleaseDate,
    string Path,
    long? Size,
    string? Sha256,
    string? Sha1,
    string? Md5,
    IReadOnlyList<DellPciInfo> Pci,
    IReadOnlyList<DellPnpInfo> Pnp,
    IReadOnlyList<DellOs> OperatingSystems,
    Uri? DetailsUrl);

/// <summary>
/// Pure parsing of Dell's catalogs. CatalogIndexPC.cab lists one catalog cab per model (keyed by the
/// BIOS system ID, which is the SMBIOS SKU, e.g. "081C"); each model catalog lists SoftwareComponents.
/// Both are UTF-16 XML in the "openmanage/cm/dm" namespace and can be large, so they are read with a
/// streaming XmlReader one element at a time and matched on local names.
/// </summary>
internal static class DellCatalog
{
    /// <summary>Component types offered: drivers, plus BIOS and firmware (flagged as firmware).</summary>
    private static readonly HashSet<string> OfferedTypes = new(StringComparer.OrdinalIgnoreCase) { "DRVR", "BIOS", "FRMW" };

    /// <summary>Streams the top-level elements named <paramref name="localName"/> from a (possibly UTF-16) XML stream.</summary>
    public static async IAsyncEnumerable<XElement> StreamElementsAsync(Stream xml, string localName, [EnumeratorCancellation] CancellationToken ct)
    {
        var settings = new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = true, IgnoreComments = true };
        using var reader = XmlReader.Create(xml, settings);
        await reader.MoveToContentAsync().ConfigureAwait(false);
        while (!reader.EOF)
        {
            ct.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == localName)
            {
                yield return (XElement)await XNode.ReadFromAsync(reader, ct).ConfigureAwait(false);
            }
            else if (!await reader.ReadAsync().ConfigureAwait(false))
            {
                break;
            }
        }
    }

    /// <summary>The ManifestInformation of the GroupManifest whose Model systemID equals <paramref name="systemId"/>.</summary>
    public static DellModelCatalogRef? ModelFromGroupManifest(XElement groupManifest, string systemId)
    {
        var models = groupManifest.Descendants().Where(e => e.Name.LocalName == "Model");
        if (!models.Any(m => string.Equals(((string?)m.Attribute("systemID"))?.Trim(), systemId.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var info = groupManifest.Elements().FirstOrDefault(e => e.Name.LocalName == "ManifestInformation");
        var path = ((string?)info?.Attribute("path"))?.Trim();
        return string.IsNullOrEmpty(path)
            ? null
            : new DellModelCatalogRef(path, Hash(info!, "SHA256"), Display(groupManifest)?.Trim());
    }

    public static DellComponent? ParseComponent(XElement c)
    {
        var path = ((string?)c.Attribute("path"))?.Trim();
        var version = ((string?)c.Attribute("vendorVersion"))?.Trim();
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(version))
        {
            return null;
        }

        var devices = Child(c, "SupportedDevices");
        var pci = devices?.Descendants().Where(e => e.Name.LocalName == "PCIInfo")
            .Select(p => new DellPciInfo(
                Attr(p, "vendorID") ?? string.Empty,
                Attr(p, "deviceID") ?? string.Empty,
                Attr(p, "subVendorID"),
                Attr(p, "subDeviceID")))
            .Where(p => p.VendorId.Length > 0 && p.DeviceId.Length > 0)
            .ToList() ?? [];
        var pnp = devices?.Descendants().Where(e => e.Name.LocalName == "PnPInfo")
            .Select(p => new DellPnpInfo(Child(p, "PNPID")?.Value.Trim() ?? string.Empty, Child(p, "PnPProductID")?.Value.Trim() ?? string.Empty))
            .Where(p => p.PnpId.Length > 0 && p.ProductId.Length > 0)
            .ToList() ?? [];
        var os = Child(c, "SupportedOperatingSystems")?.Elements().Where(e => e.Name.LocalName == "OperatingSystem")
            .Select(o => new DellOs(Attr(o, "osCode") ?? string.Empty, Attr(o, "osArch") ?? string.Empty, Attr(o, "majorVersion") ?? string.Empty, Display(o) ?? string.Empty))
            .ToList() ?? [];

        return new DellComponent(
            Attr(c, "releaseID") ?? path,
            Display(Child(c, "Name")) ?? path,
            (string?)Child(c, "ComponentType")?.Attribute("value") ?? string.Empty,
            Display(Child(c, "Category")) ?? string.Empty,
            version,
            ParseReleaseDate(Attr(c, "releaseDate")),
            path,
            long.TryParse(Attr(c, "size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null,
            Hash(c, "SHA256"),
            Hash(c, "SHA1"),
            Hash(c, "MD5") ?? Attr(c, "hashMD5"),
            pci,
            pnp,
            os,
            WindowsCatalogHelpers.TryUri((string?)Child(c, "ImportantInfo")?.Attribute("URL")));
    }

    /// <summary>
    /// Whether the component is offered on this system: a driver, BIOS or firmware whose OS list has a
    /// Windows (majorVersion 10) entry for this architecture. Windows 11 entries (osCode W21*/W11* or
    /// "Windows 11" in the name) count only from build 22000; on Windows 11, Windows 10 entries count too.
    /// Components with no OS list (some firmware) are not OS-specific.
    /// </summary>
    public static bool AppliesTo(DellComponent c, SystemInfo system)
    {
        if (!OfferedTypes.Contains(c.ComponentType))
        {
            return false;
        }

        if (c.OperatingSystems.Count == 0)
        {
            return true;
        }

        var isWindows11 = WindowsCatalogHelpers.IsWindows11(system);
        return c.OperatingSystems.Any(os =>
            os.MajorVersion == "10" &&
            string.Equals(os.Arch, system.Architecture, StringComparison.OrdinalIgnoreCase) &&
            (isWindows11 || !IsWindows11Entry(os)));
    }

    /// <summary>True when the component names one of the device's PCI or PnP IDs.</summary>
    public static bool Matches(DellComponent c, ParsedDevice device)
    {
        foreach (var (raw, parsed) in device.Ids)
        {
            if (parsed is not null && string.Equals(parsed.Bus, "PCI", StringComparison.Ordinal) && c.Pci.Any(p => PciMatches(p, parsed)))
            {
                return true;
            }

            if (c.Pnp.Any(p => PnpMatches(p, raw, parsed)))
            {
                return true;
            }
        }

        return false;
    }

    public static DriverOffer ToOffer(DellComponent c, string instanceId, string sourceId, string sourceName)
    {
        var url = new Uri("https://downloads.dell.com/" + c.Path.TrimStart('/'));
        var firmware = !string.Equals(c.ComponentType, "DRVR", StringComparison.OrdinalIgnoreCase);
        return new DriverOffer
        {
            SourceId = sourceId,
            SourceName = sourceName,
            Title = c.Name,
            Version = c.VendorVersion,
            ReleaseDate = c.ReleaseDate,
            DeviceInstanceId = instanceId,
            Category = string.IsNullOrWhiteSpace(c.Category) ? (firmware ? "Firmware" : "Driver") : c.Category,
            Description = $"Dell Update Package {c.ReleaseId}",
            IsFirmware = firmware,
            Download = new DownloadSpec
            {
                Url = url,
                FileName = WindowsHttp.FileNameOf(url),
                Sha256 = c.Sha256,
                Sha1 = c.Sha256 is null ? c.Sha1 : null,
                Md5 = c.Sha256 is null && c.Sha1 is null ? c.Md5 : null,
                SizeBytes = c.Size,
                ExpectedSigner = DellCatalogSource.Signer,
            },
            Install = new InstallSpec
            {
                Method = InstallMethod.DellUpdatePackage,
                RebootExitCodes = [2],
            },
            DetailsUrl = c.DetailsUrl,
        };
    }

    internal static DateOnly? ParseReleaseDate(string? text) =>
        WindowsCatalogHelpers.ParseDate(text?.Replace(",", ", ", StringComparison.Ordinal).Replace(",  ", ", ", StringComparison.Ordinal), "MMMM d, yyyy");

    private static bool IsWindows11Entry(DellOs os) =>
        os.OsCode.StartsWith("W21", StringComparison.OrdinalIgnoreCase) ||
        os.OsCode.StartsWith("W11", StringComparison.OrdinalIgnoreCase) ||
        os.Display.Contains("Windows 11", StringComparison.OrdinalIgnoreCase);

    /// <summary>Vendor and device must match; when Dell gives a subsystem, SUBSYS_{subDevice}{subVendor} must match too.</summary>
    private static bool PciMatches(DellPciInfo p, HardwareId id)
    {
        if (!string.Equals(p.VendorId, id.Vendor, StringComparison.OrdinalIgnoreCase) || !string.Equals(p.DeviceId, id.Device, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrEmpty(p.SubVendorId) || string.IsNullOrEmpty(p.SubDeviceId))
        {
            return true;
        }

        return string.Equals(id.SubSys, p.SubDeviceId + p.SubVendorId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A four-digit hex PNPID is a USB/HID vendor ID (VID_0BDA&amp;PID_4014). Anything else ("DLL", "DELL") is an
    /// ACPI-style ID: ACPI\DLL07A9 or HID\DLL07A9&amp;Col01.
    /// </summary>
    private static bool PnpMatches(DellPnpInfo p, string raw, HardwareId? parsed)
    {
        if (p.PnpId.Length == 4 && p.PnpId.All(char.IsAsciiHexDigit))
        {
            return parsed is not null &&
                   string.Equals(parsed.Vendor, p.PnpId, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(parsed.Device, p.ProductId, StringComparison.OrdinalIgnoreCase);
        }

        var slash = raw.IndexOf('\\', StringComparison.Ordinal);
        var tail = slash >= 0 ? raw[(slash + 1)..] : raw;
        var token = p.PnpId + p.ProductId;
        return tail.StartsWith(token, StringComparison.OrdinalIgnoreCase) && (tail.Length == token.Length || tail[token.Length] is '&' or '\\');
    }

    private static XElement? Child(XElement? parent, string localName) =>
        parent?.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    private static string? Display(XElement? parent) =>
        parent?.Elements().FirstOrDefault(e => e.Name.LocalName == "Display")?.Value.Trim();

    private static string? Attr(XElement e, string name)
    {
        var value = ((string?)e.Attribute(name))?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string? Hash(XElement parent, string algorithm)
    {
        var value = Child(parent, "Cryptography")?.Elements()
            .FirstOrDefault(h => h.Name.LocalName == "Hash" && string.Equals((string?)h.Attribute("algorithm"), algorithm, StringComparison.OrdinalIgnoreCase))
            ?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
