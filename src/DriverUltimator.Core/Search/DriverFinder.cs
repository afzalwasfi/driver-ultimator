using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Search;

/// <summary>
/// Searches every model catalog and the free-text driver search at once. A catalog that fails is
/// recorded in <see cref="FinderResult.Sources"/> and never stops the others.
/// </summary>
public sealed partial class DriverFinder(IReadOnlyList<IModelCatalog> catalogs, IDriverSearch? driverSearch, IAppLog log)
{
    /// <summary>Shorter queries match too much to be useful.</summary>
    public const int MinQueryLength = 3;

    internal const int ModelsPerCatalog = 8;
    internal const int DriverLimit = 20;

    public IReadOnlyList<IModelCatalog> Catalogs { get; } = catalogs;

    public IDriverSearch? DriverSearch { get; } = driverSearch;

    public bool IsAvailable => Catalogs.Count > 0 || DriverSearch is not null;

    public IModelCatalog? CatalogFor(ModelMatch model) =>
        Catalogs.FirstOrDefault(c => string.Equals(c.Id, model.CatalogId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Searches every model catalog and, when there is one, the device driver search.</summary>
    public Task<FinderResult> SearchAsync(string query, IProgress<string>? status, CancellationToken ct) =>
        SearchCoreAsync(query, includeDevices: true, status, ct);

    /// <summary>Searches the model catalogs only, for a query that is a model key such as "83B2".</summary>
    public Task<FinderResult> FindModelsAsync(string query, IProgress<string>? status, CancellationToken ct) =>
        SearchCoreAsync(query, includeDevices: false, status, ct);

    private async Task<FinderResult> SearchCoreAsync(string query, bool includeDevices, IProgress<string>? status, CancellationToken ct)
    {
        var q = Normalize(query);
        if (q.Count(char.IsLetterOrDigit) < MinQueryLength)
        {
            return new FinderResult(q, [], [], []);
        }

        ct.ThrowIfCancellationRequested();
        status?.Report($"Searching for {q}");
        var modelRuns = Catalogs.Select(c => RunAsync(c.Id, c.DisplayName, () => FindModelsLooselyAsync(c, q, ct), ct)).ToList();
        var driverRun = includeDevices && DriverSearch is { } search
            ? RunAsync(search.Id, search.DisplayName, async () => DistinctDrivers(await search.SearchAsync(q, DriverLimit, status, ct).ConfigureAwait(false)), ct)
            : null;

        // A source that ignores the token must not hold up a cancelled search; its late answer is dropped.
        var all = driverRun is null ? modelRuns.Cast<Task>() : modelRuns.Cast<Task>().Append(driverRun);
        await Task.WhenAll(all).WaitAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var models = new List<(IReadOnlyList<ModelMatch>? Items, SourceReport Report)>(modelRuns.Count);
        foreach (var run in modelRuns)
        {
            models.Add(await run.ConfigureAwait(false));
        }

        (IReadOnlyList<DriverOffer>? Items, SourceReport Report)? drivers = driverRun is null ? null : await driverRun.ConfigureAwait(false);

        var reports = models.Select(m => m.Report).ToList();
        if (drivers is not null)
        {
            reports.Add(drivers.Value.Report);
        }

        log.Info($"Search '{q}': {string.Join(", ", reports.Select(r => $"{r.SourceId} {(r.Succeeded ? r.OfferCount.ToString(CultureInfo.InvariantCulture) : "failed")}"))}");
        return new FinderResult(
            q,
            RankAcrossCatalogs(models.Select(m => m.Items ?? []), q),
            drivers?.Items ?? [],
            reports);
    }

    /// <summary>
    /// Each catalog ranks its own models; across catalogs, a model whose key, name or alias is exactly
    /// the query comes first (a Lenovo "IdeaPad 330" before a Dell "Latitude 3330"), else catalog order.
    /// </summary>
    private static List<ModelMatch> RankAcrossCatalogs(IEnumerable<IReadOnlyList<ModelMatch>> perCatalog, string query)
    {
        var wanted = SearchText.Compact(query);
        bool IsExact(ModelMatch m) =>
            SearchText.Compact(m.Key) == wanted || SearchText.Compact(m.Name) == wanted || m.Aliases.Any(a => SearchText.Compact(a) == wanted);

        return [.. perCatalog.SelectMany(models => models).OrderByDescending(IsExact)];
    }

    /// <summary>A catalog's models without repeats, at most <see cref="ModelsPerCatalog"/>.</summary>
    private static IReadOnlyList<ModelMatch> DistinctModels(IReadOnlyList<ModelMatch> models) =>
        [.. models
            .DistinctBy(m => (m.CatalogId.ToUpperInvariant(), m.Key.ToUpperInvariant(), m.Name.ToUpperInvariant()))
            .Take(ModelsPerCatalog)];

    /// <summary>Driver packages without repeats of the same download, at most <see cref="DriverLimit"/>.</summary>
    private static IReadOnlyList<DriverOffer> DistinctDrivers(IReadOnlyList<DriverOffer> drivers)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return [.. drivers.Where(d => d.Download is not { } download || seen.Add(download.Url.AbsoluteUri)).Take(DriverLimit)];
    }

    /// <summary>
    /// Asks a catalog for models, and when nothing matches, asks again without screen sizes: Dell lists
    /// the "XPS 13 9310" as "XPS Notebook 9310", so the "13" alone would hide it.
    /// </summary>
    private static async Task<IReadOnlyList<ModelMatch>> FindModelsLooselyAsync(IModelCatalog catalog, string query, CancellationToken ct)
    {
        var found = DistinctModels(await catalog.FindModelsAsync(query, ModelsPerCatalog, ct).ConfigureAwait(false));
        return found.Count == 0 && WithoutScreenSizes(query) is { } looser
            ? DistinctModels(await catalog.FindModelsAsync(looser, ModelsPerCatalog, ct).ConfigureAwait(false))
            : found;
    }

    /// <summary>
    /// The query without its screen sizes: one- and two-digit words, also written "13.3", "15,6",
    /// 14", "15-inch" or "13in". Null when that changes nothing or leaves too little.
    /// </summary>
    internal static string? WithoutScreenSizes(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var kept = words.Where(w => !ScreenSize().IsMatch(w)).ToArray();
        var looser = string.Join(' ', kept);
        return kept.Length == words.Length || looser.Count(char.IsLetterOrDigit) < MinQueryLength ? null : looser;
    }

    [GeneratedRegex("""^[0-9]{1,2}([.,][0-9])?("|\u201D|\u2033|''|-?inch(es)?|in)?$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScreenSize();

    /// <summary>
    /// Cleans pasted text so it searches the same as typed text, keeping its case: invisible characters
    /// (zero-width spaces, byte-order marks) and symbols such as "\u2122" go, full-width letters and digits
    /// become plain ones, an HTML-escaped "&amp;amp;" in a hardware ID becomes "&amp;", and white space folds.
    /// </summary>
    public static string Normalize(string? query)
    {
        var sb = new StringBuilder(query?.Length ?? 0);
        foreach (var ch in query ?? string.Empty)
        {
            switch (char.GetUnicodeCategory(ch))
            {
                case UnicodeCategory.Format:
                    break;
                case UnicodeCategory.OtherSymbol:
                    sb.Append(' ');
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }

        var text = sb.ToString().Normalize(NormalizationForm.FormKC).Replace("&amp;", "&", StringComparison.OrdinalIgnoreCase);
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private async Task<(IReadOnlyList<T>? Items, SourceReport Report)> RunAsync<T>(
        string id, string name, Func<Task<IReadOnlyList<T>>> run, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var items = await Task.Run(run, ct).ConfigureAwait(false);
            return (items, new SourceReport(id, name, true, items.Count, null, sw.Elapsed));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Error($"Search in {id} failed", ex);
            return (null, new SourceReport(id, name, false, 0, Describe(ex), sw.Elapsed));
        }
    }

    /// <summary>Why a source failed, in words for the user rather than "A task was canceled."</summary>
    internal static string Describe(Exception ex) => ex switch
    {
        OperationCanceledException or TimeoutException => "It didn't answer in time. Try again later.",
        HttpRequestException { StatusCode: not null } => ex.Message,
        HttpRequestException { InnerException: { } inner } =>
            $"It couldn't be reached: {inner.GetBaseException().Message} Check your internet connection.",
        HttpRequestException => $"{ex.Message.TrimEnd('.')}. Check your internet connection.",
        _ => ex.Message,
    };
}
