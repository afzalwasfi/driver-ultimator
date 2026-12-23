using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// Dell's official per-model catalog (the one Dell Command | Update uses): CatalogIndexPC maps the
/// system SKU to a model catalog of Dell Update Packages.
/// </summary>
public sealed class DellCatalogSource : IDriverSource
{
    /// <summary>Authenticode subject of Dell Update Packages ("CN=Dell Inc", ...).</summary>
    public const string Signer = "Dell";

    private static readonly Uri IndexUrl = new("https://downloads.dell.com/catalog/CatalogIndexPC.cab");

    private readonly IAppLog _log;
    private readonly string _cacheDirectory;
    private readonly CatalogCache _cache;
    private readonly CabExtractor _cab;

    public DellCatalogSource(HttpClient http, IProcessRunner runner, IAppLog log, string cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
        _cacheDirectory = cacheDirectory;
        _cache = new CatalogCache(http, cacheDirectory);
        _cab = new CabExtractor(runner);
    }

    public string Id => "dell";

    public string DisplayName => "Dell official catalog";

    public bool IsSupported(SystemInfo system) =>
        system.Os == OsFamily.Windows &&
        system.Manufacturer?.Contains("Dell", StringComparison.OrdinalIgnoreCase) == true;

    public async Task<IReadOnlyList<DriverOffer>> FindOffersAsync(
        SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct)
    {
        var sku = system.SystemSku?.Trim();
        if (string.IsNullOrEmpty(sku))
        {
            _log.Warn("dell: the system SKU is unknown, so the Dell catalog cannot be used.");
            return [];
        }

        status?.Report("Downloading the Dell catalog index");
        var indexXml = await DownloadAndExtractAsync(IndexUrl, "dell/CatalogIndexPC.cab", null, ct).ConfigureAwait(false);
        DellModelCatalogRef? model = null;
        var indexStream = File.OpenRead(indexXml);
        await using (indexStream.ConfigureAwait(false))
        {
            await foreach (var group in DellCatalog.StreamElementsAsync(indexStream, "GroupManifest", ct).ConfigureAwait(false))
            {
                model = DellCatalog.ModelFromGroupManifest(group, sku);
                if (model is not null)
                {
                    break;
                }
            }
        }

        if (model is null)
        {
            _log.Info($"dell: Dell's catalog index has no entry for system ID {sku}.");
            return [];
        }

        var modelUrl = new Uri("https://downloads.dell.com/" + model.Path.TrimStart('/'));
        _log.Info($"dell: using {modelUrl} ({model.Name})");
        status?.Report($"Downloading the Dell catalog for {system.Model ?? sku}");
        var modelXml = await DownloadAndExtractAsync(modelUrl, "dell/" + WindowsHttp.FileNameOf(modelUrl), model.Sha256, ct).ConfigureAwait(false);

        var parsedDevices = ParsedDevice.From(devices);
        var offers = new List<DriverOffer>();
        var modelStream = File.OpenRead(modelXml);
        await using (modelStream.ConfigureAwait(false))
        {
            await foreach (var element in DellCatalog.StreamElementsAsync(modelStream, "SoftwareComponent", ct).ConfigureAwait(false))
            {
                var component = DellCatalog.ParseComponent(element);
                if (component is null || !DellCatalog.AppliesTo(component, system))
                {
                    continue;
                }

                offers.AddRange(parsedDevices
                    .Where(d => DellCatalog.Matches(component, d))
                    .Select(d => DellCatalog.ToOffer(component, d.Device.InstanceId, Id, DisplayName, DellCatalog.DriverVersionFor(component, d))));
            }
        }

        var result = WindowsCatalogHelpers.NewestPerDevice(offers);
        _log.Info($"dell: {result.Count} offers.");
        return result;
    }

    private async Task<string> DownloadAndExtractAsync(Uri url, string cacheKey, string? sha256, CancellationToken ct)
    {
        var cabPath = await _cache.GetFileAsync(url, cacheKey, ct, sha256).ConfigureAwait(false);
        var outDir = Path.Combine(_cacheDirectory, "dell", "extracted", Path.GetFileNameWithoutExtension(cabPath));
        return await _cab.ExtractSingleFileAsync(cabPath, outDir, ct).ConfigureAwait(false);
    }
}
