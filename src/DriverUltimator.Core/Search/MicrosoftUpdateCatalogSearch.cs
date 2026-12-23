using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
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
/// search. The catalog shows 25 rows a page, newest first, and a hardware ID often has hundreds of rows (one per
/// Windows target and PC maker), so later pages are read until there are enough packages.
/// </summary>
public sealed partial class MicrosoftUpdateCatalogSearch : IDriverSearch
{
    /// <summary>Shorter queries are not sent: the catalog would answer with unrelated updates.</summary>
    internal const int MinQueryLength = 3;

    internal const int Concurrency = 4;

    /// <summary>
    /// Result pages read at most per search. "PCI\VEN_8086&amp;DEV_24FD" has 1000 rows on 40 pages, and its first
    /// page holds only 2 packages.
    /// </summary>
    internal const int MaxPages = 4;

    private readonly HttpClient _http;
    private readonly IAppLog _log;
    private readonly string _architecture;

    /// <param name="http">Shared client.</param>
    /// <param name="log">Log.</param>
    /// <param name="architecture">"x64", "arm64" or "x86": packages built for another one are left out. Defaults to this PC's.</param>
    public MicrosoftUpdateCatalogSearch(HttpClient http, IAppLog log, string? architecture = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(log);
        _http = http;
        _log = log;
        _architecture = architecture ?? RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            _ => "x64",
        };
    }

    public string Id => "mucatalog";

    public string DisplayName => "Microsoft Update Catalog";

    public async Task<IReadOnlyList<DriverOffer>> SearchAsync(string query, int limit, IProgress<string>? status, CancellationToken ct)
    {
        var text = CleanQuery(query);
        if (text.Length < MinQueryLength || limit <= 0)
        {
            return [];
        }

        status?.Report("Searching the Microsoft Update Catalog");
        var rows = await FetchRowsAsync(text, limit, ct).ConfigureAwait(false);
        var packages = Collapse(rows);
        if (packages.Count == 0)
        {
            _log.Info($"mucatalog: \"{text}\" found {rows.Count} rows and no driver packages.");
            return [];
        }

        status?.Report($"Looking up {Math.Min(limit, packages.Count)} downloads");
        var offers = await ResolveAsync(packages, limit, ct).ConfigureAwait(false);
        _log.Info($"mucatalog: \"{text}\" found {rows.Count} rows, {packages.Count} packages, {offers.Count} offered.");
        return offers;
    }

    /// <summary>
    /// The query as sent: trimmed, with "&lt;", "&gt;" and "&amp;#" taken out. The catalog's request filter
    /// rejects those and answers with its error page ("Realtek &lt;audio&gt;" gave error 8DDD0010).
    /// </summary>
    internal static string CleanQuery(string? query) =>
        SpaceRegex().Replace(UnsafeRegex().Replace(query ?? string.Empty, " "), " ").Trim();

    /// <summary>
    /// The rows of the first result pages: more pages are read, one at a time, while the packages found are fewer
    /// than <paramref name="limit"/>, up to <see cref="MaxPages"/>. A later page that fails ends the reading with
    /// what was found; a failed first page throws.
    /// </summary>
    private async Task<List<MuCatalogRow>> FetchRowsAsync(string text, int limit, CancellationToken ct)
    {
        var html = await FetchSearchPageAsync(text, 0, ct).ConfigureAwait(false);
        var rows = MuCatalogSearchParser.Parse(html).ToList();
        var pages = Math.Min(MuCatalogSearchParser.PageCount(html), MaxPages);
        for (var page = 1; page < pages && Collapse(rows).Count < limit; page++)
        {
            try
            {
                rows.AddRange(MuCatalogSearchParser.Parse(await FetchSearchPageAsync(text, page, ct).ConfigureAwait(false)));
            }
            catch (HttpRequestException ex)
            {
                _log.Warn($"mucatalog: page {page + 1} of \"{text}\" could not be read: {ex.Message}");
                break;
            }
        }

        return rows;
    }

    /// <summary>
    /// Offers for the first <paramref name="limit"/> packages, best first, that are built for this PC's architecture
    /// and have a download. Each package's details page gives its architecture (the results do not), and rows of
    /// one package share one file, so one download lookup per package is enough. Packages that are left out make
    /// room for the next ones.
    /// </summary>
    private async Task<List<DriverOffer>> ResolveAsync(IReadOnlyList<MuCatalogPackage> packages, int limit, CancellationToken ct)
    {
        var offers = new List<DriverOffer>(Math.Min(limit, packages.Count));
        var next = 0;
        while (offers.Count < limit && next < packages.Count)
        {
            var batch = packages.Skip(next).Take(limit - offers.Count).ToList();
            next += batch.Count;
            var results = new DriverOffer?[batch.Count];
            await Parallel.ForEachAsync(
                Enumerable.Range(0, batch.Count),
                new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = ct },
                async (i, token) => results[i] = await ResolveAsync(batch[i], token).ConfigureAwait(false)).ConfigureAwait(false);
            offers.AddRange(results.OfType<DriverOffer>());
        }

        return offers;
    }

    private async Task<DriverOffer?> ResolveAsync(MuCatalogPackage package, CancellationToken ct)
    {
        var updateId = package.Row.UpdateId;
        var details = await MicrosoftUpdateCatalogSource.ReadDetailsAsync(_http, _log, updateId, ct).ConfigureAwait(false);
        if (!MuCatalogDetailsParser.FitsArchitecture(details?.Architecture, _architecture))
        {
            _log.Info($"mucatalog: leaving out update {updateId} ({package.Row.Title}): it is built for {details!.Architecture}, not {_architecture}.");
            return null;
        }

        var download = await MicrosoftUpdateCatalogSource.ResolveDownloadAsync(_http, _log, updateId, ct).ConfigureAwait(false);
        return download is null ? null : ToOffer(package, download);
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

    /// <summary>
    /// One result page. Failures, timeouts and the catalog's error page throw <see cref="HttpRequestException"/>
    /// with a readable message.
    /// </summary>
    private async Task<string> FetchSearchPageAsync(string query, int page, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(MicrosoftUpdateCatalogSource.QueryTimeout);
        string html;
        try
        {
            html = await WindowsHttp.GetStringAsync(_http, MicrosoftUpdateCatalogSource.SearchUrl(query, page), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException(
                $"The Microsoft Update Catalog did not answer within {MicrosoftUpdateCatalogSource.QueryTimeout.TotalSeconds:0} seconds. Try again later.", ex);
        }

        if (MuCatalogSearchParser.ErrorNumber(html) is { } error)
        {
            throw new HttpRequestException($"The Microsoft Update Catalog could not run this search (error {error}). Try again later, or try other words.");
        }

        return html;
    }

    [GeneratedRegex("[<>]|&#")]
    private static partial Regex UnsafeRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
