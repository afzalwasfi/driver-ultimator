using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DriverUltimator.Core.Matching;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Versioning;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>Where a model's catalog cab lives, from CatalogIndexPC.</summary>
internal sealed record DellModelCatalogRef(string Path, string? Sha256, string? Name);

/// <summary>One model of a CatalogIndexPC entry: brand display ("Latitude"), model display ("7420") and BIOS system ID.</summary>
internal sealed record DellIndexModel(string Brand, string Model, string SystemId);

/// <summary>A CatalogIndexPC entry: the models one catalog covers, and where that catalog lives.</summary>
internal sealed record DellIndexEntry(IReadOnlyList<DellIndexModel> Models, DellModelCatalogRef Catalog);

internal sealed record DellPciInfo(string VendorId, string DeviceId, string? SubVendorId, string? SubDeviceId);

internal sealed record DellPnpInfo(string PnpId, string ProductId);

internal sealed record DellOs(string OsCode, string Arch, string MajorVersion, string Display);

/// <summary>
/// One device a package lists: Dell's component ID for it, the kind of INF that installs it ("base" for the
/// driver itself, "extension" or "component" for add-ons; packages from before DCH drivers list only base
/// drivers) and its hardware IDs written the way Windows writes them (PCI\VEN_8086&amp;DEV_2723&amp;SUBSYS_00808086,
/// USB\VID_8087&amp;PID_0026&amp;REV_0000). An extension INF is listed by its extension ID instead.
/// </summary>
internal sealed record DellDevice(string? ComponentId, string InfType, IReadOnlyList<string> HardwareIds);

/// <summary>
/// A base driver INF of a DCH package: the version of the driver it installs (Device@version) and the
/// devices it names, in the form the matching uses.
/// </summary>
internal sealed record DellDchDriver(string? Version, IReadOnlyList<DellPciInfo> Pci, IReadOnlyList<DellPnpInfo> Pnp);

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
    Uri? DetailsUrl)
{
    /// <summary>
    /// Every device the package lists, from SupportedDevices or, for DCH drivers, SupportedDCHDevices.
    /// </summary>
    public IReadOnlyList<DellDevice> Devices { get; init; } = [];

    /// <summary>The base driver INFs of a DCH package; empty for older packages.</summary>
    public IReadOnlyList<DellDchDriver> DchDrivers { get; init; } = [];
}

/// <summary>
/// Pure parsing of Dell's catalogs. CatalogIndexPC.cab lists one catalog cab per model (keyed by the
/// BIOS system ID, which is the SMBIOS SKU, e.g. "081C"); each model catalog lists SoftwareComponents.
/// Both are UTF-16 XML in the "openmanage/cm/dm" namespace and can be large, so they are read with a
/// streaming XmlReader one element at a time and matched on local names.
/// </summary>
internal static partial class DellCatalog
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

        return CatalogRef(groupManifest);
    }

    /// <summary>
    /// Every model a GroupManifest of CatalogIndexPC covers, with its catalog, or null when the entry has no
    /// catalog path or no model. In the real index each entry names one brand and one model.
    /// </summary>
    public static DellIndexEntry? ParseIndexEntry(XElement groupManifest)
    {
        var catalog = CatalogRef(groupManifest);
        if (catalog is null)
        {
            return null;
        }

        var models = new List<DellIndexModel>();
        foreach (var brand in Child(groupManifest, "SupportedSystems")?.Elements().Where(e => e.Name.LocalName == "Brand") ?? [])
        {
            var brandName = Display(brand) ?? string.Empty;
            foreach (var model in brand.Elements().Where(e => e.Name.LocalName == "Model"))
            {
                var systemId = Attr(model, "systemID");
                var modelName = Display(model);
                if (systemId is not null && !string.IsNullOrEmpty(modelName))
                {
                    models.Add(new DellIndexModel(brandName, modelName, systemId.ToUpperInvariant()));
                }
            }
        }

        return models.Count == 0 ? null : new DellIndexEntry(models, catalog);
    }

    /// <summary>
    /// The names a model is sold under, from its brand ("Latitude", "XPS Notebook") and model text ("7420",
    /// "Inspiron 14 7420 2-in-1", "3630,Precision 3630 XL Tower"). The model text is split at commas, and the
    /// brand is put in front only when the text does not already start with the brand's first word.
    /// </summary>
    public static IReadOnlyList<string> ModelNames(DellIndexModel model)
    {
        var brandWord = model.Brand.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return model.Model
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => brandWord.Length == 0 || StartsWithWord(part, brandWord) ? part : model.Brand + " " + part)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static DellComponent? ParseComponent(XElement c)
    {
        var path = ((string?)c.Attribute("path"))?.Trim();
        var version = ((string?)c.Attribute("vendorVersion"))?.Trim();
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(version))
        {
            return null;
        }

        // Older packages list their devices in SupportedDevices, DCH drivers in SupportedDCHDevices. Of a DCH
        // driver only the base driver INFs are matched to devices, not its extension or software component INFs.
        var dchDrivers = Child(c, "SupportedDCHDevices")?.Elements()
            .Where(d => d.Name.LocalName == "Device" && string.Equals(Attr(d, "infType") ?? "base", "base", StringComparison.OrdinalIgnoreCase))
            .Select(d => new DellDchDriver(Attr(d, "version"), PciOf(d), PnpOf(d)))
            .ToList() ?? [];
        var devices = Child(c, "SupportedDevices");
        var pci = (devices is null ? [] : PciOf(devices)).Concat(dchDrivers.SelectMany(d => d.Pci)).ToList();
        var pnp = (devices is null ? [] : PnpOf(devices)).Concat(dchDrivers.SelectMany(d => d.Pnp)).ToList();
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
            WindowsCatalogHelpers.TryUri((string?)Child(c, "ImportantInfo")?.Attribute("URL")))
        {
            Devices = ParseDevices(c),
            DchDrivers = dchDrivers,
        };
    }

    private static List<DellPciInfo> PciOf(XElement devices) =>
        devices.Descendants().Where(e => e.Name.LocalName == "PCIInfo")
            .Select(p => new DellPciInfo(
                Attr(p, "vendorID") ?? string.Empty,
                Attr(p, "deviceID") ?? string.Empty,
                Attr(p, "subVendorID"),
                Attr(p, "subDeviceID")))
            .Where(p => p.VendorId.Length > 0 && p.DeviceId.Length > 0)
            .ToList();

    private static List<DellPnpInfo> PnpOf(XElement devices) =>
        devices.Descendants().Where(e => e.Name.LocalName == "PnPInfo")
            .Select(p => new DellPnpInfo(Child(p, "PNPID")?.Value.Trim() ?? string.Empty, Child(p, "PnPProductID")?.Value.Trim() ?? string.Empty))
            .Where(p => p.PnpId.Length > 0 && p.ProductId.Length > 0)
            .Concat(devices.Descendants().Where(e => e.Name.LocalName == "Generic").Select(g => PnpOfGeneric(g.Value)).OfType<DellPnpInfo>())
            .ToList();

    /// <summary>
    /// Whether the component is offered on this system: a driver, BIOS or firmware whose OS list has a
    /// Windows (majorVersion 10) entry for this architecture. Windows 11 entries (osCode W21*/W11* or
    /// "Windows 11" in the name) count only from build 22000; on Windows 11, Windows 10 entries count too.
    /// Components with no OS list (some firmware) are not OS-specific.
    /// </summary>
    public static bool AppliesTo(DellComponent c, SystemInfo system) =>
        AppliesTo(c, WindowsCatalogHelpers.IsWindows11(system), system.Architecture);

    /// <summary>
    /// The same rule as <see cref="AppliesTo(DellComponent, SystemInfo)"/> for a chosen Windows generation
    /// and architecture ("x64") instead of a running system.
    /// </summary>
    public static bool AppliesTo(DellComponent c, bool windows11, string architecture) =>
        IsOfferedType(c) &&
        (c.OperatingSystems.Count == 0 || Lists(c, false, architecture) || (windows11 && Lists(c, true, architecture)));

    /// <summary>True for drivers, BIOS and firmware, the component types offered.</summary>
    public static bool IsOfferedType(DellComponent c) => OfferedTypes.Contains(c.ComponentType);

    /// <summary>
    /// True when the component's OS list names Windows 11 (or, when <paramref name="windows11"/> is false,
    /// Windows 10) for <paramref name="architecture"/>. Components with no OS list name neither.
    /// </summary>
    public static bool Lists(DellComponent c, bool windows11, string architecture) =>
        c.OperatingSystems.Any(os =>
            os.MajorVersion == "10" &&
            string.Equals(os.Arch, architecture, StringComparison.OrdinalIgnoreCase) &&
            IsWindows11Entry(os) == windows11);

    /// <summary>True when the component names one of the device's PCI or PnP IDs.</summary>
    public static bool Matches(DellComponent c, ParsedDevice device) => Matches(c.Pci, c.Pnp, device);

    /// <summary>
    /// The version of the driver a DCH package installs for the device: the version of the base driver INF
    /// that names the device, the highest when several do. A DCH package's own version often numbers the
    /// whole bundle instead (Killer Wi-Fi Controller Driver 40.26.403.22335 installs the 24.40.0.4 driver), so
    /// comparing it with the installed driver would offer the package forever. Null when no versioned base
    /// INF names the device, which includes every package from before DCH drivers; the package version is
    /// then compared, as it always was for those.
    /// </summary>
    public static string? DriverVersionFor(DellComponent c, ParsedDevice device) =>
        c.DchDrivers
            .Where(d => d.Version is not null && Matches(d.Pci, d.Pnp, device))
            .Select(d => d.Version!)
            .OrderByDescending(DriverVersion.ParseOrNull, Comparer<DriverVersion?>.Create(WindowsCatalogHelpers.CompareVersions))
            .FirstOrDefault();

    /// <summary>
    /// The offer for <paramref name="c"/>. <paramref name="driverVersion"/>, when given, is what the offer is
    /// compared by (with the installed driver and with other offers); the package version is still shown.
    /// </summary>
    public static DriverOffer ToOffer(DellComponent c, string? instanceId, string sourceId, string sourceName, string? driverVersion = null)
    {
        var url = new Uri("https://downloads.dell.com/" + c.Path.TrimStart('/'));
        var firmware = !string.Equals(c.ComponentType, "DRVR", StringComparison.OrdinalIgnoreCase);
        return new DriverOffer
        {
            SourceId = sourceId,
            SourceName = sourceName,
            Title = c.Name,
            Version = c.VendorVersion,
            ComparableVersion = driverVersion,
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

    private static bool Matches(IReadOnlyList<DellPciInfo> pci, IReadOnlyList<DellPnpInfo> pnp, ParsedDevice device)
    {
        foreach (var (raw, parsed) in device.Ids)
        {
            if (parsed is not null && string.Equals(parsed.Bus, "PCI", StringComparison.Ordinal) && pci.Any(p => PciMatches(p, parsed)))
            {
                return true;
            }

            if (pnp.Any(p => PnpMatches(p, raw, parsed)))
            {
                return true;
            }
        }

        return false;
    }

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

    /// <summary>
    /// A hardware ID of a DCH driver in the PnPInfo form the matching already knows: USB\VID_8087&amp;PID_0026
    /// (with or without &amp;REV_ and &amp;MI_ parts, which are not compared for PnPInfo either) gives vendor 8087
    /// and product 0026, and ACPI\INT33E0 gives INT and 33E0. Other IDs (SWC\..., IBTPCI\...) are not matched.
    /// </summary>
    private static DellPnpInfo? PnpOfGeneric(string text)
    {
        var id = text.Trim();
        if (UsbGenericId().Match(id) is { Success: true } usb)
        {
            return new DellPnpInfo(usb.Groups[1].Value.ToUpperInvariant(), usb.Groups[2].Value.ToUpperInvariant());
        }

        // An ACPI vendor of four hex letters would read as a USB vendor ID, so it is left out.
        var acpi = AcpiGenericId().Match(id);
        return acpi.Success && !acpi.Groups[1].Value.All(char.IsAsciiHexDigit)
            ? new DellPnpInfo(acpi.Groups[1].Value.ToUpperInvariant(), acpi.Groups[2].Value.ToUpperInvariant())
            : null;
    }

    [GeneratedRegex(@"^(?:USB|HID)\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})(?:&|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UsbGenericId();

    [GeneratedRegex(@"^ACPI\\([A-Z]{3,4})([0-9A-F]{4})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AcpiGenericId();

    /// <summary>
    /// The devices of SupportedDevices (older packages) and SupportedDCHDevices (DCH drivers). A device can
    /// come out with no hardware ID: BIOS and firmware packages name the device only by its display name.
    /// </summary>
    private static List<DellDevice> ParseDevices(XElement c)
    {
        var devices = new List<DellDevice>();
        foreach (var list in c.Elements().Where(e => e.Name.LocalName is "SupportedDevices" or "SupportedDCHDevices"))
        {
            foreach (var device in list.Elements().Where(e => e.Name.LocalName == "Device"))
            {
                var ids = new List<string>();
                if (Attr(device, "id") is { } extensionId)
                {
                    ids.Add(extensionId.ToUpperInvariant());
                }

                foreach (var e in device.Elements())
                {
                    var id = e.Name.LocalName switch
                    {
                        "PCIInfo" => PciHardwareId(e),
                        "PnPInfo" => PnpHardwareId(e),
                        "Generic" => e.Value.Trim().ToUpperInvariant(),
                        _ => null,
                    };
                    if (!string.IsNullOrEmpty(id))
                    {
                        ids.Add(id);
                    }
                }

                devices.Add(new DellDevice(Attr(device, "componentID"), Attr(device, "infType") ?? "base", ids));
            }
        }

        return devices;
    }

    /// <summary>PCI\VEN_v&amp;DEV_d, with &amp;SUBSYS_{subDevice}{subVendor} when Dell gives a subsystem.</summary>
    private static string? PciHardwareId(XElement p)
    {
        var vendor = Attr(p, "vendorID");
        var device = Attr(p, "deviceID");
        if (vendor is null || device is null)
        {
            return null;
        }

        var subVendor = Attr(p, "subVendorID");
        var subDevice = Attr(p, "subDeviceID");
        var id = $"PCI\\VEN_{vendor}&DEV_{device}" + (subVendor is null || subDevice is null ? string.Empty : $"&SUBSYS_{subDevice}{subVendor}");
        return id.ToUpperInvariant();
    }

    /// <summary>
    /// USB\VID_v&amp;PID_p for a four-digit hex vendor ID, otherwise an ACPI ID (ACPI\DLL07A9). Some entries
    /// name the vendor in ACPIID instead of PNPID.
    /// </summary>
    private static string? PnpHardwareId(XElement p)
    {
        var vendor = (Child(p, "PNPID") ?? Child(p, "ACPIID"))?.Value.Trim();
        var product = Child(p, "PnPProductID")?.Value.Trim();
        if (string.IsNullOrEmpty(vendor) || string.IsNullOrEmpty(product))
        {
            return null;
        }

        var id = vendor.Length == 4 && vendor.All(char.IsAsciiHexDigit) ? $"USB\\VID_{vendor}&PID_{product}" : $"ACPI\\{vendor}{product}";
        return id.ToUpperInvariant();
    }

    private static DellModelCatalogRef? CatalogRef(XElement groupManifest)
    {
        var info = groupManifest.Elements().FirstOrDefault(e => e.Name.LocalName == "ManifestInformation");
        var path = ((string?)info?.Attribute("path"))?.Trim();
        return string.IsNullOrEmpty(path)
            ? null
            : new DellModelCatalogRef(path, Hash(info!, "SHA256"), Display(groupManifest)?.Trim());
    }

    private static bool StartsWithWord(string text, string word) =>
        text.StartsWith(word, StringComparison.OrdinalIgnoreCase) &&
        (text.Length == word.Length || !char.IsLetterOrDigit(text[word.Length]));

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
