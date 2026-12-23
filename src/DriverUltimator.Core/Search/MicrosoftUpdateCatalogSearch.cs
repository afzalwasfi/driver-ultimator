using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;
using DriverUltimator.Core.Versioning;

namespace DriverUltimator.Core.Search;

/// <summary>One driver package of a catalog search: the rows Microsoft lists for it, once per Windows target.</summary>
/// <param name="Row">The row whose update ID is used for the download and the details page.</param>
/// <param name="Targets">The Windows versions it is for, in words.</param>
/// <param name="FitsWindows10Or11">True when it names a Windows 10 or 11 client target and is not an ARM64 build.</param>
internal sealed record MuCatalogPackage(MuCatalogRow Row, string Targets, bool FitsWindows10Or11);

/// <summary>
/// Free-text driver search on the Microsoft Update Catalog (https://catalog.update.microsoft.com). Names such as
/// "Intel Wireless-AC 9560" and hardware IDs such as "PCI\VEN_8086&amp;DEV_9DF0" both go straight to the catalog's
/// search. The catalog answers with its first 25 rows only, so one search gives a handful of packages.
/// </summary>
public sealed class MicrosoftUpdateCatalogSearch : IDriverSearch
{
    /// <summary>Shorter queries are not sent: the catalog would answer with unrelated updates.</summary>
    internal const int MinQueryLength = 3;

    internal const int Concurrency = 4;

    private readonly HttpClient _http;
    private readonly IAppLog _log;

    public MicrosoftUpdateCatalogSearch(HttpClient http, IAppLog log)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(log);
        _http = http;
        _log = log;
    }

    public string Id => "mucatalog";

    public string DisplayName => "Microsoft Update Catalog";

    public async Task<IReadOnlyList<DriverOffer>> SearchAsync(string query, int limit, IProgress<string>? status, CancellationToken ct)
    {
        var text = query?.Trim() ?? string.Empty;
        if (text.Length < MinQueryLength || limit <= 0)
        {
            return [];
        }

        status?.Report("Searching the Microsoft Update Catalog");
        var html = await FetchSearchPageAsync(text, ct).ConfigureAwait(false);
        var rows = MuCatalogSearchParser.Parse(html);
        var packages = Collapse(rows).Take(limit).ToList();
        if (packages.Count == 0)
        {
            _log.Info($"mucatalog: \"{text}\" found {rows.Count} rows and no driver packages.");
            return [];
        }

        // Rows of one package share one file, so one lookup per package is enough.
        status?.Report($"Looking up {packages.Count} downloads");
        var downloads = new MuCatalogDownload?[packages.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, packages.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = ct },
            async (i, token) => downloads[i] = await MicrosoftUpdateCatalogSource.ResolveDownloadAsync(_http, _log, packages[i].Row.UpdateId, token).ConfigureAwait(false)).ConfigureAwait(false);

        var offers = new List<DriverOffer>(packages.Count);
        for (var i = 0; i < packages.Count; i++)
        {
            if (downloads[i] is { } download)
            {
                offers.Add(ToOffer(packages[i], download));
            }
        }

        _log.Info($"mucatalog: \"{text}\" found {rows.Count} rows, {packages.Count} packages, {offers.Count} with a download.");
        return offers;
    }

    /// <summary>
    /// Driver packages from a results page, best first. Only driver rows are kept (the "Drivers (...)"
    /// classifications, firmware included; "Updates", "Security Updates" and the like are not drivers). Rows
    /// with the same title, version and size are one package listed once per Windows target; they share one
    /// file, so they become one entry. Packages for Windows 10 or 11 that are not ARM64 builds come first, then
    /// the most recently updated, then the highest version.
    /// </summary>
    internal static IReadOnlyList<MuCatalogPackage> Collapse(IEnumerable<MuCatalogRow> rows) =>
        rows
            .Where(r => IsDriver(r.Classification))
            .GroupBy(r => (Title: r.Title.ToUpperInvariant(), Version: r.Version?.ToUpperInvariant(), r.SizeBytes))
            .Select(ToPackage)
            .OrderByDescending(p => p.FitsWindows10Or11)
            .ThenByDescending(p => p.Row.LastUpdated)
            .ThenByDescending(p => DriverVersion.ParseOrNull(p.Row.Version), Comparer<DriverVersion?>.Create(WindowsCatalogHelpers.CompareVersions))
            .ToList();

    internal static bool IsDriver(string classification) =>
        classification.StartsWith("Drivers", StringComparison.OrdinalIgnoreCase) ||
        classification.Contains("Firmware", StringComparison.OrdinalIgnoreCase);

    internal static DriverOffer ToOffer(MuCatalogPackage package, MuCatalogDownload download)
    {
        var offer = MicrosoftUpdateCatalogSource.ToOffer(package.Row, download, null) with { Description = package.Targets };
        return offer.Download is { } spec ? offer with { Download = spec with { FileName = ReadableFileName(offer.Title, spec.FileName) } } : offer;
    }

    /// <summary>
    /// The catalog names its files by GUID and hash ("9ca2b92e-…_171e52….cab"). Saved to a folder,
    /// the package title reads better; the GUID's first block keeps two builds of one title apart.
    /// </summary>
    internal static string ReadableFileName(string title, string catalogFileName)
    {
        var extension = Path.GetExtension(catalogFileName);
        var id = Path.GetFileNameWithoutExtension(catalogFileName).Split('-', '_')[0];
        var name = FinderHelpers.FolderNameFor(title);
        return id.Length > 0 && id != name ? $"{name} ({id}){extension}" : name + extension;
    }

    /// <summary>
    /// The package's targets come from all its rows. Its own row is the one for the oldest Windows 10 release
    /// (Windows 10 builds also install on Windows 11), else the first row on the page.
    /// </summary>
    private static MuCatalogPackage ToPackage(IEnumerable<MuCatalogRow> group)
    {
        var rows = group.ToList();
        var targets = rows.SelectMany(r => MuCatalogOsRule.Targets(r.Products)).ToList();
        var row = rows
            .Select(r => (Row: r, Windows10: MuCatalogOsRule.Targets(r.Products).Where(t => !t.IsWindows11).Select(t => (int?)t.MinBuild).Min()))
            .OrderBy(r => r.Windows10 ?? int.MaxValue)
            .First().Row;
        var description = targets.Count > 0 ? "For " + MuCatalogOsRule.Describe(targets) : row.Products;
        var isArm = row.Title.Contains("arm64", StringComparison.OrdinalIgnoreCase);
        return new MuCatalogPackage(row, description, targets.Count > 0 && !isArm);
    }

    /// <summary>One search. Failures and timeouts throw <see cref="HttpRequestException"/> with a readable message.</summary>
    private async Task<string> FetchSearchPageAsync(string query, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(MicrosoftUpdateCatalogSource.QueryTimeout);
        try
        {
            return await WindowsHttp.GetStringAsync(_http, MicrosoftUpdateCatalogSource.SearchUrl(query), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException(
                $"The Microsoft Update Catalog did not answer within {MicrosoftUpdateCatalogSource.QueryTimeout.TotalSeconds:0} seconds. Try again later.", ex);
        }
    }
}
