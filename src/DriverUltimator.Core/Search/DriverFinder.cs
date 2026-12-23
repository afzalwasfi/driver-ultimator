using System.Diagnostics;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Search;

/// <summary>
/// Searches every model catalog and the free-text driver search at once. A catalog that fails is
/// recorded in <see cref="FinderResult.Sources"/> and never stops the others.
/// </summary>
public sealed class DriverFinder(IReadOnlyList<IModelCatalog> catalogs, IDriverSearch? driverSearch, IAppLog log)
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
        if (q.Length < MinQueryLength)
        {
            return new FinderResult(q, [], [], []);
        }

        status?.Report($"Searching for {q}");
        var modelRuns = Catalogs.Select(c => RunAsync(c.Id, c.DisplayName, () => FindModelsLooselyAsync(c, q, ct), r => r.Count, ct)).ToList();
        var driverRun = includeDevices && DriverSearch is { } search
            ? RunAsync(search.Id, search.DisplayName, () => search.SearchAsync(q, DriverLimit, status, ct), r => r.Count, ct)
            : null;

        var models = await Task.WhenAll(modelRuns).ConfigureAwait(false);
        (IReadOnlyList<DriverOffer>? Items, SourceReport Report)? drivers = driverRun is null ? null : await driverRun.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var reports = models.Select(m => m.Report).ToList();
        if (drivers is not null)
        {
            reports.Add(drivers.Value.Report);
        }

        log.Info($"Search '{q}': {string.Join(", ", reports.Select(r => $"{r.SourceId} {(r.Succeeded ? r.OfferCount.ToString(System.Globalization.CultureInfo.InvariantCulture) : "failed")}"))}");
        return new FinderResult(
            q,
            [.. models.SelectMany(m => m.Items ?? [])],
            drivers?.Items ?? [],
            reports);
    }

    /// <summary>
    /// Asks a catalog for models, and when nothing matches, asks again without screen sizes: Dell lists
    /// the "XPS 13 9310" as "XPS Notebook 9310", so the "13" alone would hide it.
    /// </summary>
    private static async Task<IReadOnlyList<ModelMatch>> FindModelsLooselyAsync(IModelCatalog catalog, string query, CancellationToken ct)
    {
        var found = await catalog.FindModelsAsync(query, ModelsPerCatalog, ct).ConfigureAwait(false);
        return found.Count == 0 && WithoutScreenSizes(query) is { } looser
            ? await catalog.FindModelsAsync(looser, ModelsPerCatalog, ct).ConfigureAwait(false)
            : found;
    }

    /// <summary>The query without its one- and two-digit words, or null when that changes nothing or leaves too little.</summary>
    internal static string? WithoutScreenSizes(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var kept = words.Where(w => w.Length > 2 || !w.All(char.IsAsciiDigit)).ToArray();
        var looser = string.Join(' ', kept);
        return kept.Length == words.Length || looser.Length < MinQueryLength ? null : looser;
    }

    /// <summary>Trims and folds runs of white space, so pasted model names search the same as typed ones.</summary>
    public static string Normalize(string? query) =>
        string.Join(' ', (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private async Task<(IReadOnlyList<T>? Items, SourceReport Report)> RunAsync<T>(
        string id, string name, Func<Task<IReadOnlyList<T>>> run, Func<IReadOnlyList<T>, int> count, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var items = await Task.Run(run, ct).ConfigureAwait(false);
            return (items, new SourceReport(id, name, true, count(items), null, sw.Elapsed));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Error($"Search in {id} failed", ex);
            return (null, new SourceReport(id, name, false, 0, ex.Message, sw.Elapsed));
        }
    }
}
