using System.Xml.Linq;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;

namespace DriverUltimator.Core.Search;

/// <summary>
/// Searches HP's official catalog (the one HP Image Assistant uses) by model name or baseboard SystemID.
/// The platform list names every platform and the Windows releases HP has a reference catalog for; the
/// reference catalog of one release lists the platform's current SoftPaqs.
/// </summary>
public sealed class HpModelCatalog : IModelCatalog
{
    private static readonly Uri PlatformListUrl = new("https://hpia.hpcloud.hp.com/ref/platformList.cab");

    private readonly IAppLog _log;
    private readonly string _cacheDirectory;
    private readonly CatalogCache _cache;
    private readonly CabExtractor _cab;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    /// <summary>One listing at a time: two loads of the same reference catalog would extract into the same folder.</summary>
    private readonly SemaphoreSlim _listGate = new(1, 1);

    /// <summary>
    /// Listings already read, by catalog address, so switching Windows versions back and forth is instant. Like
    /// the platform list, a listing is read again once it is older than <see cref="CatalogCache.MaxAge"/>, so an
    /// app left open does not keep showing SoftPaqs HP has since replaced.
    /// </summary>
    private readonly Dictionary<Uri, (IReadOnlyList<DriverOffer> Offers, DateTimeOffset ReadAt)> _listings = [];
    private volatile HpPlatforms? _platforms;

    public HpModelCatalog(HttpClient http, IProcessRunner runner, IAppLog log, string cacheDirectory, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
        _cacheDirectory = cacheDirectory;
        _time = time ?? TimeProvider.System;
        _cache = new CatalogCache(http, cacheDirectory, _time);
        _cab = new CabExtractor(runner);
    }

    public string Id => "hp";

    public string DisplayName => "HP official catalog";

    public async Task<IReadOnlyList<ModelMatch>> FindModelsAsync(string query, int limit, CancellationToken ct)
    {
        var platforms = await PlatformsAsync(ct).ConfigureAwait(false);
        return ModelSearch.Find(platforms.Models, query, limit, Id, "HP");
    }

    public async Task<IReadOnlyList<CatalogOs>> GetOsOptionsAsync(ModelMatch model, CancellationToken ct)
    {
        var releases = await ReleasesAsync(model, ct).ConfigureAwait(false);
        return releases
            .Select(r => new CatalogOs(OsId(r), $"Windows {(r.IsWindows11 ? "11" : "10")}, version {r.ReleaseDisplay}", r.IsWindows11, r.Build))
            .DistinctBy(o => o.Id, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(o => o.IsWindows11)
            .ThenByDescending(o => o.Build)
            .ToList();
    }

    public async Task<IReadOnlyList<DriverOffer>> GetDriversAsync(ModelMatch model, CatalogOs os, IProgress<string>? status, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(os);
        var releases = await ReleasesAsync(model, ct).ConfigureAwait(false);
        var release = releases.FirstOrDefault(r => string.Equals(OsId(r), os.Id, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"HP lists no catalog for {model.Name} ({model.Key}) on \"{os.Display}\".", nameof(os));

        var url = HpPlatformList.ReferenceUrl(model.Key, release);
        await _listGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_listings.TryGetValue(url, out var known) && IsFresh(known.ReadAt))
            {
                return known.Offers;
            }

            _log.Info($"hp: listing every SoftPaq for {model.Name} ({model.Key}) from {url}");
            status?.Report($"Downloading the HP catalog for {model.Name}");
            var reference = await LoadXmlAsync(url, "hp/" + WindowsHttp.FileNameOf(url), ct).ConfigureAwait(false);
            var offers = HpReferenceCatalog.Parse(reference).AllOffers(Id, DisplayName);
            _log.Info($"hp: {offers.Count} SoftPaqs for {model.Name} on {os.Display}.");

            // A few listings are plenty to keep; each is a few hundred offers at most.
            if (_listings.Count >= 8 && !_listings.ContainsKey(url))
            {
                _listings.Clear();
            }

            _listings[url] = (offers, _time.GetUtcNow());
            return offers;
        }
        finally
        {
            _listGate.Release();
        }
    }

    /// <summary>"11.0.24H2" or "10.0.2009": the Windows generation and release file name, as in the catalog address.</summary>
    private static string OsId(HpOsRelease release) =>
        $"{(release.IsWindows11 ? "11.0" : "10.0")}.{release.ReleaseFileName}";

    private async Task<IReadOnlyList<HpOsRelease>> ReleasesAsync(ModelMatch model, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!string.Equals(model.CatalogId, Id, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The model {model.Name} comes from the \"{model.CatalogId}\" catalog, not HP's.", nameof(model));
        }

        var platforms = await PlatformsAsync(ct).ConfigureAwait(false);
        if (platforms.Releases.TryGetValue(model.Key, out var releases))
        {
            return releases;
        }

        _log.Info($"hp: HP's platform list has no entry for SystemID {model.Key}.");
        return [];
    }

    /// <summary>
    /// The parsed platform list, loaded once per instance and again once it is older than
    /// <see cref="CatalogCache.MaxAge"/>. Concurrent first calls share one load; a load that fails or is
    /// cancelled is not kept, so the next call tries again.
    /// </summary>
    private async Task<HpPlatforms> PlatformsAsync(CancellationToken ct)
    {
        if (_platforms is { } loaded && IsFresh(loaded.ReadAt))
        {
            return loaded;
        }

        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_platforms is not { } current || !IsFresh(current.ReadAt))
            {
                var doc = await LoadXmlAsync(PlatformListUrl, "hp/platformList.cab", ct).ConfigureAwait(false);
                current = HpPlatforms.Parse(doc, _time.GetUtcNow());
                _platforms = current;
                _log.Info($"hp: the platform list names {current.Models.Count} platforms.");
            }

            return current;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>True while something read at <paramref name="readAt"/> is younger than the on-disk cache's limit.</summary>
    private bool IsFresh(DateTimeOffset readAt)
    {
        var age = _time.GetUtcNow() - readAt;
        return age < CatalogCache.MaxAge && age > -CatalogCache.MaxAge;
    }

    private async Task<XDocument> LoadXmlAsync(Uri url, string cacheKey, CancellationToken ct)
    {
        var cabPath = await _cache.GetFileAsync(url, cacheKey, ct).ConfigureAwait(false);

        // A folder of its own, because the scan's HP source empties its extraction folder before each use.
        var outDir = Path.Combine(_cacheDirectory, "hp", "search", Path.GetFileNameWithoutExtension(cabPath));
        var xmlPath = await _cab.ExtractSingleFileAsync(cabPath, outDir, ct).ConfigureAwait(false);
        var stream = File.OpenRead(xmlPath);
        await using (stream.ConfigureAwait(false))
        {
            return await XDocument.LoadAsync(stream, LoadOptions.None, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The platform list reduced to what the search needs: one model per platform, keyed by its SystemID in
    /// upper case (as Windows reports the baseboard product), and the 64-bit releases of each.
    /// </summary>
    private sealed class HpPlatforms
    {
        private HpPlatforms(IReadOnlyList<ModelEntry> models, IReadOnlyDictionary<string, IReadOnlyList<HpOsRelease>> releases, DateTimeOffset readAt)
        {
            Models = models;
            Releases = releases;
            ReadAt = readAt;
        }

        public IReadOnlyList<ModelEntry> Models { get; }

        public IReadOnlyDictionary<string, IReadOnlyList<HpOsRelease>> Releases { get; }

        public DateTimeOffset ReadAt { get; }

        public static HpPlatforms Parse(XDocument platformList, DateTimeOffset readAt)
        {
            var models = new List<ModelEntry>();
            var releases = new Dictionary<string, IReadOnlyList<HpOsRelease>>(StringComparer.OrdinalIgnoreCase);
            foreach (var platform in platformList.Root?.Elements("Platform") ?? [])
            {
                var key = ((string?)platform.Element("SystemID"))?.Trim().ToUpperInvariant();
                var names = platform.Elements("ProductName")
                    .Select(n => n.Value.Trim())
                    .Where(n => n.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (string.IsNullOrEmpty(key) || names.Count == 0 || releases.ContainsKey(key))
                {
                    continue;
                }

                models.Add(new ModelEntry(key, names));
                releases[key] = HpPlatformList.ReleasesOf(platform);
            }

            return new HpPlatforms(models, releases, readAt);
        }
    }
}
