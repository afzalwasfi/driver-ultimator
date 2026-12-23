using System.Xml.Linq;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// HP's official driver catalog, the one HP Image Assistant uses: the platform list maps the
/// baseboard ID to the Windows releases HP supports, and the per-release reference catalog maps
/// device hardware IDs to SoftPaqs.
/// </summary>
public sealed class HpCatalogSource : IDriverSource
{
    /// <summary>Authenticode subject of HP SoftPaqs ("CN=HP Inc., OU=HP Cybersecurity, O=HP Inc., ..."), checked on sp142678.</summary>
    public const string Signer = "HP Inc.";

    private static readonly Uri PlatformListUrl = new("https://hpia.hpcloud.hp.com/ref/platformList.cab");

    private readonly IAppLog _log;
    private readonly string _cacheDirectory;
    private readonly CatalogCache _cache;
    private readonly CabExtractor _cab;

    public HpCatalogSource(HttpClient http, IProcessRunner runner, IAppLog log, string cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
        _cacheDirectory = cacheDirectory;
        _cache = new CatalogCache(http, cacheDirectory);
        _cab = new CabExtractor(runner);
    }

    public string Id => "hp";

    public string DisplayName => "HP official catalog";

    public bool IsSupported(SystemInfo system) =>
        system.Os == OsFamily.Windows && IsHp(system.Manufacturer);

    public async Task<IReadOnlyList<DriverOffer>> FindOffersAsync(
        SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct)
    {
        var systemId = system.BaseboardProduct?.Trim();
        if (string.IsNullOrEmpty(systemId))
        {
            _log.Warn("hp: the baseboard product ID is unknown, so the HP catalog cannot be used.");
            return [];
        }

        if (!string.Equals(system.Architecture, "x64", StringComparison.OrdinalIgnoreCase))
        {
            _log.Info($"hp: HP reference catalogs are used for 64-bit Intel/AMD Windows only (this is {system.Architecture}).");
            return [];
        }

        status?.Report("Downloading the HP platform list");
        var platformList = await LoadXmlAsync(PlatformListUrl, "hp/platformList.cab", ct).ConfigureAwait(false);
        var releases = HpPlatformList.ReleasesFor(platformList, systemId);
        if (releases.Count == 0)
        {
            _log.Info($"hp: HP's platform list has no entry for baseboard {systemId}.");
            return [];
        }

        var release = HpPlatformList.Select(releases, system.WindowsBuild ?? 0, system.WindowsDisplayVersion);
        if (release is null)
        {
            _log.Info($"hp: HP has no reference catalog for baseboard {systemId} on Windows build {system.WindowsBuild}.");
            return [];
        }

        var url = HpPlatformList.ReferenceUrl(systemId, release);
        _log.Info($"hp: using {url}");
        status?.Report($"Downloading the HP catalog for {system.Model ?? systemId}");
        var reference = await LoadXmlAsync(url, "hp/" + WindowsHttp.FileNameOf(url), ct).ConfigureAwait(false);
        var offers = HpReferenceCatalog.Parse(reference).BuildOffers(devices, Id, DisplayName);
        _log.Info($"hp: {offers.Count} SoftPaqs match devices on this PC.");
        return offers;
    }

    internal static bool IsHp(string? manufacturer)
    {
        var m = manufacturer?.Trim();
        return !string.IsNullOrEmpty(m) &&
               (string.Equals(m, "HP", StringComparison.OrdinalIgnoreCase) ||
                m.StartsWith("HP ", StringComparison.OrdinalIgnoreCase) ||
                m.Contains("Hewlett-Packard", StringComparison.OrdinalIgnoreCase) ||
                m.Contains("Hewlett Packard", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<XDocument> LoadXmlAsync(Uri url, string cacheKey, CancellationToken ct)
    {
        var cabPath = await _cache.GetFileAsync(url, cacheKey, ct).ConfigureAwait(false);
        var outDir = Path.Combine(_cacheDirectory, "hp", "extracted", Path.GetFileNameWithoutExtension(cabPath));
        var xmlPath = await _cab.ExtractSingleFileAsync(cabPath, outDir, ct).ConfigureAwait(false);
        var stream = File.OpenRead(xmlPath);
        await using (stream.ConfigureAwait(false))
        {
            return await XDocument.LoadAsync(stream, LoadOptions.None, ct).ConfigureAwait(false);
        }
    }
}
