using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;
using DriverUltimator.Core.Versioning;

namespace DriverUltimator.Core.Search;

/// <summary>
/// Searches Dell's official catalog (the one Dell Command | Update uses) by model name or system ID.
/// CatalogIndexPC lists one catalog per model; a model catalog holds every Dell Update Package Dell has
/// published for it, old versions included, so only the newest version of each package is offered.
/// </summary>
public sealed class DellModelCatalog : IModelCatalog
{
    private const string Architecture = "x64";
    private const string Windows11Id = "windows11";
    private const string Windows10Id = "windows10";

    /// <summary>How many parsed model catalogs are kept in memory, as for HP's listings.</summary>
    private const int MaxModelCatalogs = 8;

    private static readonly Uri IndexUrl = new("https://downloads.dell.com/catalog/CatalogIndexPC.cab");

    private readonly IAppLog _log;
    private readonly string _cacheDirectory;
    private readonly CatalogCache _cache;
    private readonly CabExtractor _cab;
    private readonly SemaphoreSlim _indexGate = new(1, 1);
    private readonly SemaphoreSlim _modelGate = new(1, 1);
    private readonly TimeProvider _time;

    /// <summary>Parsed model catalogs by catalog path, guarded by <see cref="_modelGate"/>.</summary>
    private readonly Dictionary<string, Loaded<IReadOnlyList<DellComponent>>> _components = new(StringComparer.OrdinalIgnoreCase);
    private volatile Loaded<DellIndex>? _index;

    public DellModelCatalog(HttpClient http, IProcessRunner runner, IAppLog log, string cacheDirectory, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
        _cacheDirectory = cacheDirectory;
        _time = time ?? TimeProvider.System;
        _cache = new CatalogCache(http, cacheDirectory, _time);
        _cab = new CabExtractor(runner);
    }

    public string Id => "dell";

    public string DisplayName => "Dell official catalog";

    public async Task<IReadOnlyList<ModelMatch>> FindModelsAsync(string query, int limit, CancellationToken ct)
    {
        var index = await IndexAsync(ct).ConfigureAwait(false);
        return ModelSearch.Find(index.Models, query, limit, Id, "Dell");
    }

    /// <summary>
    /// "Windows 11" and/or "Windows 10", whichever the model's catalog names for 64-bit Intel/AMD. Dell
    /// catalogs do not target a Windows build, so <see cref="CatalogOs.Build"/> is 0.
    /// </summary>
    public async Task<IReadOnlyList<CatalogOs>> GetOsOptionsAsync(ModelMatch model, CancellationToken ct)
    {
        var components = await ComponentsAsync(model, null, ct).ConfigureAwait(false);
        var offered = components.Where(DellCatalog.IsOfferedType).ToList();
        var options = new List<CatalogOs>();
        if (offered.Any(c => DellCatalog.Lists(c, true, Architecture)))
        {
            options.Add(new CatalogOs(Windows11Id, "Windows 11", true, 0));
        }

        if (offered.Any(c => DellCatalog.Lists(c, false, Architecture)))
        {
            options.Add(new CatalogOs(Windows10Id, "Windows 10", false, 0));
        }

        return options;
    }

    /// <summary>
    /// The newest version of every driver, BIOS and firmware package for the chosen Windows. A package is
    /// identified by its type and name (each version has its own release ID). As on a scanned PC, Windows
    /// 10 packages count on Windows 11, but within a package a version listed for Windows 11 is preferred.
    /// Packages that a newer package replaces under another name are left out.
    /// </summary>
    public async Task<IReadOnlyList<DriverOffer>> GetDriversAsync(ModelMatch model, CatalogOs os, IProgress<string>? status, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(os);
        var windows11 = os.Id switch
        {
            Windows11Id => true,
            Windows10Id => false,
            _ => throw new ArgumentException($"\"{os.Id}\" is not a Dell catalog OS option.", nameof(os)),
        };

        var components = await ComponentsAsync(model, status, ct).ConfigureAwait(false);
        var newestPerName = components
            .Where(c => DellCatalog.AppliesTo(c, windows11, Architecture))
            .GroupBy(c => c.ComponentType + "\n" + c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => Newest(windows11 ? PreferWindows11(g) : g));
        var offers = WithoutReplaced(newestPerName, windows11)
            .Select(c => DellCatalog.ToOffer(c, null, Id, DisplayName))
            .OrderBy(o => o.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(o => o.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _log.Info($"dell: {offers.Count} packages for {model.Name} on {os.Display}.");
        return offers;
    }

    /// <summary>The versions listed for Windows 11 (or with no OS list), or all of them when none is.</summary>
    private static IEnumerable<DellComponent> PreferWindows11(IEnumerable<DellComponent> versions)
    {
        var list = versions.ToList();
        var forWindows11 = list.Where(c => c.OperatingSystems.Count == 0 || DellCatalog.Lists(c, true, Architecture)).ToList();
        return forWindows11.Count > 0 ? forWindows11 : list;
    }

    private static DellComponent Newest(IEnumerable<DellComponent> versions) => NewestFirst(versions).First();

    private static IOrderedEnumerable<DellComponent> NewestFirst(IEnumerable<DellComponent> packages) =>
        packages
            .OrderByDescending(c => DriverVersion.ParseOrNull(c.VendorVersion), Comparer<DriverVersion?>.Create(WindowsCatalogHelpers.CompareVersions))
            .ThenByDescending(c => c.ReleaseDate);

    /// <summary>
    /// Leaves out packages that a newer package replaces under another name. Dell renames packages between
    /// releases (the 2020 "Killer AX1675/1650 and Intel AX210/.../3165 Bluetooth UWD Driver" 22.0.0.2 lives on
    /// as "Intel BE2xx/AX4xx/AX2xx/9xxx and Killer BE17xx/AX16xx Bluetooth Driver"), so the old name survives
    /// the grouping by name. A renamed package keeps Dell's component ID, but one component ID can also cover
    /// different products, so a package is left out only when newer packages of the same type, which between
    /// them carry all of its component IDs, also list every hardware ID it lists for the same kind of INF.
    /// That way no device loses the newest package that names it. A package with a device that has no hardware
    /// ID is always kept, and on Windows 11 a package listed for Windows 11 is only replaced by packages that
    /// are listed for Windows 11 too.
    /// </summary>
    private static List<DellComponent> WithoutReplaced(IEnumerable<DellComponent> packages, bool windows11)
    {
        var kept = new List<DellComponent>();
        foreach (var package in NewestFirst(packages))
        {
            if (!IsReplaced(package, kept, windows11))
            {
                kept.Add(package);
            }
        }

        return kept;
    }

    private static bool IsReplaced(DellComponent package, IReadOnlyList<DellComponent> newer, bool windows11)
    {
        if (package.Devices.Count == 0 || package.Devices.Any(d => d.ComponentId is null || d.HardwareIds.Count == 0))
        {
            return false;
        }

        var componentIds = package.Devices.Select(d => d.ComponentId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var forWindows11 = windows11 && DellCatalog.Lists(package, true, Architecture);
        var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var other in newer)
        {
            if (!string.Equals(other.ComponentType, package.ComponentType, StringComparison.OrdinalIgnoreCase) ||
                !other.Devices.Any(d => d.ComponentId is not null && componentIds.Contains(d.ComponentId)) ||
                (forWindows11 && other.OperatingSystems.Count > 0 && !DellCatalog.Lists(other, true, Architecture)))
            {
                continue;
            }

            foreach (var device in other.Devices)
            {
                if (device.ComponentId is not null && componentIds.Contains(device.ComponentId))
                {
                    shared.Add(device.ComponentId);
                }

                foreach (var id in device.HardwareIds)
                {
                    listed.Add(device.InfType + " " + id);
                }
            }
        }

        return shared.Count == componentIds.Count &&
               package.Devices.All(d => d.HardwareIds.All(id => MatchedAs(id).Any(form => listed.Contains(d.InfType + " " + form))));
    }

    /// <summary>
    /// The hardware ID and the more general IDs Windows also matches the same device with: without a final
    /// "&amp;REV_xx", then without a final "&amp;SUBSYS_xxxxxxxx". USB\VID_8087&amp;PID_0026&amp;REV_0001 is served by
    /// a package that lists USB\VID_8087&amp;PID_0026, but not the other way round.
    /// </summary>
    private static IEnumerable<string> MatchedAs(string id)
    {
        yield return id;
        if (WithoutLast(id, "&REV_") is { } withoutRevision)
        {
            yield return withoutRevision;
            id = withoutRevision;
        }

        if (WithoutLast(id, "&SUBSYS_") is { } withoutSubsystem)
        {
            yield return withoutSubsystem;
        }
    }

    /// <summary><paramref name="id"/> without <paramref name="part"/> and what follows, when that is its last part.</summary>
    private static string? WithoutLast(string id, string part)
    {
        var at = id.LastIndexOf(part, StringComparison.OrdinalIgnoreCase);
        return at > 0 && id.IndexOf('&', at + 1) < 0 ? id[..at] : null;
    }

    /// <summary>
    /// The parsed catalog of <paramref name="model"/>, kept in memory so listing OS options and then drivers
    /// reads the multi-megabyte file once. The last eight models stay loaded, each for up to
    /// <see cref="CatalogCache.MaxAge"/>.
    /// </summary>
    private async Task<IReadOnlyList<DellComponent>> ComponentsAsync(ModelMatch model, IProgress<string>? status, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!string.Equals(model.CatalogId, Id, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The model {model.Name} comes from the \"{model.CatalogId}\" catalog, not Dell's.", nameof(model));
        }

        var index = await IndexAsync(ct).ConfigureAwait(false);
        if (!index.Catalogs.TryGetValue(model.Key, out var catalog))
        {
            throw new ArgumentException($"Dell's catalog index has no entry for system ID {model.Key}.", nameof(model));
        }

        await _modelGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_components.TryGetValue(catalog.Path, out var cached))
            {
                if (IsFresh(cached))
                {
                    return cached.Value;
                }

                _components.Remove(catalog.Path);
            }

            var url = new Uri("https://downloads.dell.com/" + catalog.Path.TrimStart('/'));
            _log.Info($"dell: using {url} for {model.Name} ({model.Key})");
            status?.Report($"Downloading the Dell catalog for {model.Name}");
            var xmlPath = await DownloadAndExtractAsync(url, "dell/" + WindowsHttp.FileNameOf(url), catalog.Sha256, ct).ConfigureAwait(false);
            var components = new List<DellComponent>();
            var stream = File.OpenRead(xmlPath);
            await using (stream.ConfigureAwait(false))
            {
                await foreach (var element in DellCatalog.StreamElementsAsync(stream, "SoftwareComponent", ct).ConfigureAwait(false))
                {
                    if (DellCatalog.ParseComponent(element) is { } component)
                    {
                        components.Add(component);
                    }
                }
            }

            // Each catalog takes several megabytes, so only the most recently loaded few are kept.
            while (_components.Count >= MaxModelCatalogs)
            {
                _components.Remove(_components.MinBy(e => e.Value.LoadedAt).Key);
            }

            _components[catalog.Path] = new Loaded<IReadOnlyList<DellComponent>>(components, _time.GetUtcNow());
            return components;
        }
        finally
        {
            _modelGate.Release();
        }
    }

    /// <summary>
    /// Whether something loaded at <see cref="Loaded{T}.LoadedAt"/> is still younger than the catalog cache's
    /// <see cref="CatalogCache.MaxAge"/>, so an app left open picks up packages Dell published since.
    /// </summary>
    private bool IsFresh<T>(Loaded<T> loaded)
    {
        var age = _time.GetUtcNow() - loaded.LoadedAt;
        return age < CatalogCache.MaxAge && age > -CatalogCache.MaxAge;
    }

    /// <summary>
    /// The parsed catalog index, loaded once per <see cref="CatalogCache.MaxAge"/>. Concurrent first calls share
    /// one load; a load that fails or is cancelled is not kept, so the next call tries again. It expires with
    /// the model catalogs because it holds their checksums: a model catalog downloaded again after Dell
    /// republished it would not match an old index.
    /// </summary>
    private async Task<DellIndex> IndexAsync(CancellationToken ct)
    {
        if (_index is { } loaded && IsFresh(loaded))
        {
            return loaded.Value;
        }

        await _indexGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_index is not { } current || !IsFresh(current))
            {
                var xmlPath = await DownloadAndExtractAsync(IndexUrl, "dell/CatalogIndexPC.cab", null, ct).ConfigureAwait(false);
                var entries = new List<DellIndexEntry>();
                var stream = File.OpenRead(xmlPath);
                await using (stream.ConfigureAwait(false))
                {
                    await foreach (var group in DellCatalog.StreamElementsAsync(stream, "GroupManifest", ct).ConfigureAwait(false))
                    {
                        if (DellCatalog.ParseIndexEntry(group) is { } entry)
                        {
                            entries.Add(entry);
                        }
                    }
                }

                current = new Loaded<DellIndex>(DellIndex.Build(entries), _time.GetUtcNow());
                _index = current;
                _log.Info($"dell: the catalog index names {current.Value.Models.Count} model catalogs.");
            }

            return current.Value;
        }
        finally
        {
            _indexGate.Release();
        }
    }

    private async Task<string> DownloadAndExtractAsync(Uri url, string cacheKey, string? sha256, CancellationToken ct)
    {
        var cabPath = await _cache.GetFileAsync(url, cacheKey, ct, sha256).ConfigureAwait(false);

        // A folder of its own, because the scan's Dell source empties its extraction folder before each use.
        var outDir = Path.Combine(_cacheDirectory, "dell", "search", Path.GetFileNameWithoutExtension(cabPath));
        return await _cab.ExtractSingleFileAsync(cabPath, outDir, ct).ConfigureAwait(false);
    }

    /// <summary>Something read from a catalog, and when.</summary>
    private sealed record Loaded<T>(T Value, DateTimeOffset LoadedAt);

    /// <summary>
    /// The index reduced to what the search needs: one model per catalog, keyed by its first system ID, and
    /// the catalog behind every system ID. The vendor and brand words ("Dell", "XPS Notebook") also match.
    /// </summary>
    private sealed class DellIndex
    {
        private DellIndex(IReadOnlyList<ModelEntry> models, IReadOnlyDictionary<string, DellModelCatalogRef> catalogs)
        {
            Models = models;
            Catalogs = catalogs;
        }

        public IReadOnlyList<ModelEntry> Models { get; }

        public IReadOnlyDictionary<string, DellModelCatalogRef> Catalogs { get; }

        public static DellIndex Build(IEnumerable<DellIndexEntry> entries)
        {
            var models = new List<ModelEntry>();
            var catalogs = new Dictionary<string, DellModelCatalogRef>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                var systemIds = entry.Models.Select(m => m.SystemId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (systemIds.Any(catalogs.ContainsKey))
                {
                    continue;
                }

                var names = entry.Models.SelectMany(DellCatalog.ModelNames).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var extraWords = entry.Models.Select(m => m.Brand).Append("Dell");
                models.Add(new ModelEntry(systemIds[0], [.. names, .. systemIds.Skip(1)], extraWords));
                foreach (var systemId in systemIds)
                {
                    catalogs[systemId] = entry.Catalog;
                }
            }

            return new DellIndex(models, catalogs);
        }
    }
}
