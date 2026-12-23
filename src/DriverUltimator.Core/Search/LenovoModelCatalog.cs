using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;
using DriverUltimator.Core.Versioning;

namespace DriverUltimator.Core.Search;

/// <summary>
/// Lenovo's official model catalog. Model names and their machine types come from Lenovo's model list
/// (https://download.lenovo.com/cdrt/td/catalogv2.xml, about 1.4 MB, ThinkPad, ThinkCentre and ThinkStation
/// only); the drivers of a machine type come from the same per-model catalogs the scan uses
/// (https://download.lenovo.com/catalog/{MT}_Win10.xml and _Win11.xml).
/// </summary>
public sealed partial class LenovoModelCatalog : IModelCatalog
{
    /// <summary>First build of Windows 10 (1507), the earliest target of a Lenovo Windows 10 catalog.</summary>
    internal const int FirstWindows10Build = 10240;

    internal static readonly Uri ModelListUrl = new("https://download.lenovo.com/cdrt/td/catalogv2.xml");

    private const string Windows10 = "Win10";
    private const string Windows11 = "Win11";

    private readonly IAppLog _log;
    private readonly CatalogCache _cache;
    private readonly Lock _gate = new();
    private Task<IReadOnlyList<ModelMatch>>? _models;

    public LenovoModelCatalog(HttpClient http, IProcessRunner runner, IAppLog log, string cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(log);
        _ = runner;
        _log = log;
        _cache = new CatalogCache(http, cacheDirectory);
    }

    public string Id => "lenovo";

    public string DisplayName => "Lenovo official catalog";

    public async Task<IReadOnlyList<ModelMatch>> FindModelsAsync(string query, int limit, CancellationToken ct)
    {
        if (limit <= 0 || Words(query).Length == 0)
        {
            return [];
        }

        var models = await ModelsAsync().WaitAsync(ct).ConfigureAwait(false);
        return Find(models, query, limit);
    }

    /// <summary>
    /// Windows 11 and Windows 10, each when Lenovo publishes a catalog for one of the model's machine types.
    /// The first machine type that has one is kept in <see cref="CatalogOs.Id"/> ("20L5_Win11").
    /// </summary>
    public async Task<IReadOnlyList<CatalogOs>> GetOsOptionsAsync(ModelMatch model, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(model);
        var types = MachineTypes(model);
        var win11 = FirstCatalogAsync(types, Windows11, ct);
        var win10 = FirstCatalogAsync(types, Windows10, ct);
        await Task.WhenAll(win11, win10).ConfigureAwait(false);

        var options = new List<CatalogOs>(2);
        if (await win11.ConfigureAwait(false) is { } id11)
        {
            options.Add(new CatalogOs(id11, "Windows 11", true, WindowsCatalogHelpers.FirstWindows11Build));
        }

        if (await win10.ConfigureAwait(false) is { } id10)
        {
            options.Add(new CatalogOs(id10, "Windows 10", false, FirstWindows10Build));
        }

        return options;
    }

    public async Task<IReadOnlyList<DriverOffer>> GetDriversAsync(ModelMatch model, CatalogOs os, IProgress<string>? status, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(os);
        if (!CatalogIdRegex().IsMatch(os.Id))
        {
            throw new ArgumentException($"\"{os.Id}\" is not a Lenovo catalog.", nameof(os));
        }

        var catalogUrl = CatalogUrl(os.Id);
        status?.Report("Downloading the Lenovo catalog");
        XDocument catalog;
        try
        {
            catalog = await LenovoCatalogSource.LoadAsync(_cache, catalogUrl, LenovoCatalogSource.CatalogCacheKey(catalogUrl), null, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            _log.Info($"lenovo: Lenovo has no catalog {os.Id} for {model.Name} ({catalogUrl}).");
            return [];
        }

        var refs = LenovoCatalog.ParseCatalog(catalog);
        status?.Report($"Reading {refs.Count} Lenovo package descriptions");

        // The hardware and the exact build are not known here, only the Windows release.
        var target = new LenovoTarget(os.Id.EndsWith(Windows11, StringComparison.Ordinal), null, null);
        var found = new ConcurrentBag<(LenovoPackage Package, DriverOffer Offer)>();
        await Parallel.ForEachAsync(
            refs,
            new ParallelOptions { MaxDegreeOfParallelism = LenovoCatalogSource.Concurrency, CancellationToken = ct },
            async (packageRef, token) =>
            {
                var package = await LenovoCatalogSource.LoadPackageAsync(_cache, _log, packageRef, token).ConfigureAwait(false);
                if (package is not null && LenovoCatalog.Applies(package, target) != false &&
                    LenovoCatalog.ToOffer(package, packageRef.Category, Id, DisplayName) is { } offer)
                {
                    found.Add((package, offer));
                }
            }).ConfigureAwait(false);

        var current = WithoutSuperseded([.. found]);
        var result = NewestPerInstaller(current);
        _log.Info($"lenovo: {model.Name} {os.Id}: {refs.Count} packages read, {found.Count - current.Count} superseded, {result.Count} offers.");
        return result;
    }

    /// <summary>
    /// Lenovo keeps old packages in a model's catalog after newer ones replace them, often under another name
    /// ("Intel 9560 Wireless LAN Driver (Windows 10 Version 1709)" next to "Intel WLAN Driver - 10 (1809 or
    /// Later)/11"). A package is left out when another one in the same category, also firmware or also not,
    /// installs a driver for every hardware ID it does, newer for at least one and older for none, was released no
    /// earlier, and names every Windows build the other one names in its rules (one without build rules is limited
    /// by Lenovo's detection programs, which cannot be read here). Build-specific variants ("Marvell Lan
    /// Driver - 11 (22H2)" next to "- 11 (24H2)") therefore all stay, and packages without driver blocks (tools,
    /// BIOS) are always kept.
    /// </summary>
    internal static IReadOnlyList<DriverOffer> WithoutSuperseded(IReadOnlyList<(LenovoPackage Package, DriverOffer Offer)> found)
    {
        var facts = found
            .Select(f => new PackageFacts(f.Package, f.Offer, LenovoCatalog.DriverVersionsById(f.Package), LenovoCatalog.BuildRanges(f.Package)))
            .ToList();
        return facts
            .Where(a => a.Versions.Count == 0 || !facts.Any(b => !ReferenceEquals(a.Package, b.Package) && Supersedes(b, a)))
            .Select(a => a.Offer)
            .ToList();

        static bool Supersedes(PackageFacts newer, PackageFacts older)
        {
            if (newer.Offer.IsFirmware != older.Offer.IsFirmware ||
                !string.Equals(newer.Offer.Category, older.Offer.Category, StringComparison.OrdinalIgnoreCase) ||
                (newer.Offer.ReleaseDate is { } newerDate && older.Offer.ReleaseDate is { } olderDate && newerDate < olderDate) ||
                !older.Builds.All(o => newer.Builds.Any(n => n.First <= o.First && n.Last >= o.Last)))
            {
                return false;
            }

            var strictlyNewer = false;
            foreach (var (id, olderVersion) in older.Versions)
            {
                if (!newer.Versions.TryGetValue(id, out var newerVersion) || olderVersion is null || newerVersion is null)
                {
                    return false;
                }

                var order = newerVersion.CompareTo(olderVersion);
                if (order < 0)
                {
                    return false;
                }

                strictlyNewer |= order > 0;
            }

            return strictlyNewer;
        }
    }

    private sealed record PackageFacts(
        LenovoPackage Package,
        DriverOffer Offer,
        IReadOnlyDictionary<string, DriverVersion?> Versions,
        IReadOnlyList<(int First, int Last)> Builds);

    internal static Uri CatalogUrl(string catalogId) => new($"https://download.lenovo.com/catalog/{catalogId}.xml");

    /// <summary>
    /// Reads Lenovo's model list: one match per &lt;Model&gt;, keyed by its first machine type, with the other
    /// machine types as aliases. Lenovo writes the machine types into many names ("ThinkPad T480 Type 20L5 20L6");
    /// they are cut off, unless that would leave two models with the same name.
    /// </summary>
    internal static IReadOnlyList<ModelMatch> ParseModelList(XDocument doc)
    {
        var entries = (doc.Root?.Elements("Model") ?? [])
            .Select(m => (
                Name: ((string?)m.Attribute("name"))?.Trim() ?? string.Empty,
                Types: m.Element("Types")?.Elements("Type")
                    .Select(t => t.Value.Trim().ToUpperInvariant())
                    .Where(IsMachineType)
                    .Distinct(StringComparer.Ordinal)
                    .ToList() ?? []))
            .Where(m => m.Name.Length > 0 && m.Types.Count > 0)
            .Select(m => (m.Name, m.Types, Short: ShortName(m.Name, m.Types)))
            .ToList();

        var shortCounts = entries.CountBy(e => e.Short, StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
        return entries
            .Select(e => new ModelMatch("lenovo", "Lenovo", shortCounts[e.Short] > 1 ? e.Name : e.Short, e.Types[0]) { Aliases = e.Types.Skip(1).ToList() })
            .ToList();
    }

    /// <summary>
    /// Models whose name or machine types contain every word of the query (case-insensitive, punctuation
    /// ignored), or contain the whole query with its spaces removed ("T 480" finds "T480"). Exact machine-type
    /// matches come first, then models where every word starts a word of the name, then the rest; shorter
    /// names first within each group.
    /// </summary>
    internal static IReadOnlyList<ModelMatch> Find(IReadOnlyList<ModelMatch> models, string query, int limit)
    {
        var queryWords = Words(query);
        if (queryWords.Length == 0 || limit <= 0)
        {
            return [];
        }

        var compactQuery = string.Concat(queryWords);
        var found = new List<(ModelMatch Model, int Rank)>();
        foreach (var model in models)
        {
            var types = MachineTypes(model);
            var nameWords = Words(model.Name);
            var words = nameWords.Concat(types.Select(t => t.ToLowerInvariant())).ToArray();
            var nameText = string.Join(' ', nameWords);
            var text = string.Join(' ', words);

            // A number on its own ("gen 7") means the name's number: inside a machine type ("21V7") it
            // would list unrelated models.
            var everyWord = queryWords.All(w => w.All(char.IsAsciiDigit)
                ? nameText.Contains(w, StringComparison.Ordinal)
                : text.Contains(w, StringComparison.Ordinal));
            if (!everyWord && !string.Concat(words).Contains(compactQuery, StringComparison.Ordinal))
            {
                continue;
            }

            var rank = types.Contains(compactQuery, StringComparer.OrdinalIgnoreCase) ? 0
                : queryWords.All(w => words.Any(x => x.StartsWith(w, StringComparison.Ordinal))) || StartsAtAWord(words, compactQuery) ? 1
                : 2;
            found.Add((model, rank));
        }

        return found
            .OrderBy(f => f.Rank)
            .ThenBy(f => f.Model.Name.Length)
            .ThenBy(f => f.Model.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(f => f.Model)
            .ToList();
    }

    /// <summary>
    /// One offer per installer: two descriptors sometimes point at the same file (Lenovo lists a DCH and a
    /// non-DCH entry for the same Thunderbolt firmware tool). The newest version wins, then the newest release.
    /// Packages for different Windows releases (NXP NFC for 1703, 1709 and 1803) are separate files and stay.
    /// </summary>
    internal static IReadOnlyList<DriverOffer> NewestPerInstaller(IEnumerable<DriverOffer> offers) =>
        offers
            .GroupBy(o => o.Download!.Url.AbsoluteUri, StringComparer.OrdinalIgnoreCase)
            .Select(g => g
                .OrderByDescending(o => DriverVersion.ParseOrNull(o.Version), Comparer<DriverVersion?>.Create(WindowsCatalogHelpers.CompareVersions))
                .ThenByDescending(o => o.ReleaseDate)
                .ThenBy(o => o.Description, StringComparer.Ordinal)
                .First())
            .OrderBy(o => o.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(o => o.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Lenovo files many firmware tools under device categories ("Intel Management Engine Firmware" under
    /// chipset, "USB Hub FW Utility" under docking), so the title is checked as well as the category.
    /// </summary>
    internal static bool TitleSaysFirmware(string title) => LenovoCatalog.TitleSaysFirmware(title);

    /// <summary>The model's machine types (key first), keeping only well-formed four-character ones.</summary>
    private static IReadOnlyList<string> MachineTypes(ModelMatch model) =>
        new[] { model.Key }.Concat(model.Aliases)
            .Select(t => t.Trim().ToUpperInvariant())
            .Where(IsMachineType)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static bool IsMachineType(string text) => text.Length == 4 && text.All(char.IsAsciiLetterOrDigit);

    /// <summary>"ThinkPad T480 Type 20L5 20L6" gives "ThinkPad T480"; only the model's own machine types are cut.</summary>
    private static string ShortName(string name, IReadOnlyList<string> types)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && types.Contains(words[^1], StringComparer.OrdinalIgnoreCase))
        {
            words.RemoveAt(words.Count - 1);
        }

        if (words.Count > 1 && words[^1].Equals("Type", StringComparison.OrdinalIgnoreCase))
        {
            words.RemoveAt(words.Count - 1);
        }

        return string.Join(' ', words);
    }

    /// <summary>Lower-case words, with anything that is not a letter or digit treated as a space.</summary>
    private static string[] Words(string text) =>
        new string(text.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>True when the words, read from one of them onwards without spaces, begin with the query.</summary>
    private static bool StartsAtAWord(string[] words, string compactQuery)
    {
        for (var i = 0; i < words.Length; i++)
        {
            if (string.Concat(words[i..]).StartsWith(compactQuery, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The model list, downloaded and parsed once per instance. A failed or cancelled load is not kept, so the
    /// next search tries again. The load itself is not tied to one caller's cancellation.
    /// </summary>
    private Task<IReadOnlyList<ModelMatch>> ModelsAsync()
    {
        lock (_gate)
        {
            if (_models is null || _models.IsFaulted || _models.IsCanceled)
            {
                _models = LoadModelsAsync();
            }

            return _models;
        }
    }

    private async Task<IReadOnlyList<ModelMatch>> LoadModelsAsync()
    {
        var doc = await LenovoCatalogSource.LoadAsync(_cache, ModelListUrl, "lenovo/catalogv2.xml", null, CancellationToken.None).ConfigureAwait(false);
        var models = ParseModelList(doc);
        _log.Info($"lenovo: the model list has {models.Count} models.");
        return models;
    }

    /// <summary>The first "{MT}_{os}" catalog that exists, or null. Only a 404 counts as "not published".</summary>
    private async Task<string?> FirstCatalogAsync(IReadOnlyList<string> machineTypes, string os, CancellationToken ct)
    {
        foreach (var machineType in machineTypes)
        {
            var id = $"{machineType}_{os}";
            var url = CatalogUrl(id);
            try
            {
                // Downloading (not just checking) keeps the catalog in the cache for GetDriversAsync.
                await _cache.GetFileAsync(url, LenovoCatalogSource.CatalogCacheKey(url), ct).ConfigureAwait(false);
                return id;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                // Not published for this machine type; try the next one.
            }
        }

        return null;
    }

    [GeneratedRegex("^[0-9A-Z]{4}_Win1[01]$")]
    private static partial Regex CatalogIdRegex();
}
