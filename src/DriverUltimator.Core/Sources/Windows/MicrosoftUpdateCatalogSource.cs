using System.Collections.Concurrent;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// The Microsoft Update Catalog: drivers that chip makers (Intel, AMD, Realtek and others) publish to
/// Microsoft, searched by hardware ID. A newest-wins fallback for any vendor. The engine keeps whichever
/// offer is newest across all sources.
/// </summary>
public sealed class MicrosoftUpdateCatalogSource : IDriverSource
{
    /// <summary>At most this many searches per scan, so a scan stays polite and quick.</summary>
    internal const int MaxQueries = 40;

    internal const int Concurrency = 4;

    /// <summary>Details pages read per device while looking for a package that lists the device's own IDs.</summary>
    internal const int MaxDetailChecksPerDevice = 6;

    /// <summary>Shown as the version of catalog rows that give none (the catalog itself shows "n/a").</summary>
    internal const string NoVersion = "n/a";

    /// <summary>How long one search, details page or download lookup may take.</summary>
    internal static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    private const string BaseUrl = "https://catalog.update.microsoft.com/";

    private readonly HttpClient _http;
    private readonly IAppLog _log;

    public MicrosoftUpdateCatalogSource(HttpClient http, IProcessRunner runner, IAppLog log, string cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(log);
        _ = runner;
        _ = cacheDirectory;
        _http = http;
        _log = log;
    }

    public string Id => "mucatalog";

    public string DisplayName => "Microsoft Update Catalog";

    public bool IsSupported(SystemInfo system) => system.Os == OsFamily.Windows;

    public async Task<IReadOnlyList<DriverOffer>> FindOffersAsync(
        SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct)
    {
        var build = system.WindowsBuild ?? 0;
        var plan = PlanQueries(devices);
        if (plan.Count == 0)
        {
            return [];
        }

        var queries = plan.SelectMany(p => p.Queries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        status?.Report($"Searching the Microsoft Update Catalog ({queries.Count} searches)");
        var results = new ConcurrentDictionary<string, IReadOnlyList<MuCatalogRow>?>(StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(
            queries,
            new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = ct },
            async (query, token) => results[query] = await SearchAsync(query, token).ConfigureAwait(false)).ConfigureAwait(false);

        if (results.Values.All(r => r is null))
        {
            throw new HttpRequestException("The Microsoft Update Catalog could not be reached. Check the internet connection and try again.");
        }

        // Walk each device's candidates best first and keep the first whose details page lists one of
        // the device's own hardware IDs (search hits include other PC makers' builds).
        var details = new ConcurrentDictionary<string, Lazy<Task<MuCatalogDetails?>>>(StringComparer.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(Concurrency);
        var chosen = new ConcurrentBag<(DeviceInfo Device, MuCatalogRow Row)>();
        await Parallel.ForEachAsync(
            plan,
            new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = ct },
            async (entry, token) =>
            {
                var rows = entry.Queries
                    .SelectMany(q => results.GetValueOrDefault(q) ?? [])
                    .DistinctBy(r => r.UpdateId, StringComparer.OrdinalIgnoreCase);

                // Hits of the board-specific (SUBSYS) search name this exact ID, so checking them is not
                // limited by the per-device budget that applies to the broader chip search.
                var boardHits = entry.Queries.Count > 1
                    ? (results.GetValueOrDefault(entry.Queries[0]) ?? []).Select(r => r.UpdateId).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : [];
                var ranked = MuCatalogSelection.Rank(rows, entry.Device, build, system.Architecture);
                var row = await FirstSupportedAsync(ranked, boardHits, entry.Device, system.Architecture, details, gate, token).ConfigureAwait(false);
                if (row is not null)
                {
                    chosen.Add((entry.Device, row));
                }
            }).ConfigureAwait(false);

        // Resolve download links only for the chosen rows, once per update.
        var downloads = new ConcurrentDictionary<string, MuCatalogDownload?>(StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(
            chosen.Select(c => c.Row.UpdateId).Distinct(StringComparer.OrdinalIgnoreCase),
            new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = ct },
            async (updateId, token) => downloads[updateId] = await ResolveDownloadAsync(_http, _log, updateId, token).ConfigureAwait(false)).ConfigureAwait(false);

        var offers = new List<DriverOffer>();
        foreach (var (device, row) in chosen)
        {
            if (downloads.GetValueOrDefault(row.UpdateId) is { } download)
            {
                offers.Add(ToOffer(row, download, device.InstanceId));
            }
        }

        _log.Info($"mucatalog: {queries.Count} searches, {offers.Count} offers.");
        return offers;
    }

    /// <summary>
    /// Which devices to search for and with which terms, devices without a proper driver first, capped at
    /// <see cref="MaxQueries"/> distinct searches.
    /// </summary>
    internal static IReadOnlyList<(DeviceInfo Device, IReadOnlyList<string> Queries)> PlanQueries(IReadOnlyList<DeviceInfo> devices)
    {
        var plan = new List<(DeviceInfo, IReadOnlyList<string>)>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = devices
            .Where(MuCatalogSelection.ShouldQuery)
            .OrderBy(d => MuCatalogSelection.NeedsDriver(d) ? 0 : 1);
        foreach (var device in ordered)
        {
            var queries = MuCatalogSelection.QueriesFor(device);
            var extra = queries.Count(q => !used.Contains(q));
            if (queries.Count == 0 || used.Count + extra > MaxQueries)
            {
                continue;
            }

            used.UnionWith(queries);
            plan.Add((device, queries));
        }

        return plan;
    }

    /// <summary>A search, or one of its later result pages (<paramref name="page"/> counts from 0; the catalog shows 25 rows a page).</summary>
    internal static Uri SearchUrl(string query, int page = 0) =>
        new(BaseUrl + "Search.aspx?q=" + Uri.EscapeDataString(query) + (page > 0 ? "&p=" + page.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty));

    internal static Uri DetailsUrl(string updateId) => new(BaseUrl + "ScopedViewInline.aspx?updateid=" + Uri.EscapeDataString(updateId));

    /// <summary>The offer for a catalog row; <paramref name="instanceId"/> is null when it is not for a present device.</summary>
    internal static DriverOffer ToOffer(MuCatalogRow row, MuCatalogDownload download, string? instanceId) => new()
    {
        SourceId = "mucatalog",
        SourceName = "Microsoft Update Catalog",
        Title = row.Title,
        Version = row.Version ?? NoVersion,
        ReleaseDate = row.LastUpdated,
        DeviceInstanceId = instanceId,
        Category = MuCatalogSelection.Category(row.Classification),
        Description = row.Products,
        IsFirmware = WindowsCatalogHelpers.LooksLikeFirmware(row.Classification),
        Download = new DownloadSpec
        {
            Url = download.Url,
            FileName = download.FileName,
            Sha256 = download.Sha256,
            Sha1 = download.Sha1,
            SizeBytes = row.SizeBytes,
            ExpectedSigner = "Microsoft",
        },
        Install = new InstallSpec { Method = InstallMethod.InfCab },
        DetailsUrl = DetailsUrl(row.UpdateId),
    };

    /// <summary>
    /// The first candidate whose supported hardware IDs include the device and whose architecture fits this PC.
    /// Rows of the same package (same version and size, listed once per Windows target) are skipped once one of
    /// them was refused. Candidates that only the chip search found are checked up to
    /// <see cref="MaxDetailChecksPerDevice"/> packages; <paramref name="boardHits"/> (found by the SUBSYS search)
    /// are always checked.
    /// </summary>
    private async Task<MuCatalogRow?> FirstSupportedAsync(
        IReadOnlyList<MuCatalogRow> candidates,
        IReadOnlySet<string> boardHits,
        DeviceInfo device,
        string architecture,
        ConcurrentDictionary<string, Lazy<Task<MuCatalogDetails?>>> cache,
        SemaphoreSlim gate,
        CancellationToken ct)
    {
        var refused = new HashSet<(string?, long?)>();
        var chipChecks = 0;
        foreach (var row in candidates)
        {
            if (refused.Contains((row.Version, row.SizeBytes)))
            {
                continue;
            }

            if (!boardHits.Contains(row.UpdateId) && ++chipChecks > MaxDetailChecksPerDevice)
            {
                continue;
            }

            var details = await cache.GetOrAdd(row.UpdateId, id => new Lazy<Task<MuCatalogDetails?>>(() => FetchDetailsAsync(id, gate, ct))).Value.ConfigureAwait(false);
            if (details is not null && MuCatalogDetailsParser.SupportsDevice(details.HardwareIds, device))
            {
                if (MuCatalogDetailsParser.FitsArchitecture(details.Architecture, architecture))
                {
                    return row;
                }

                _log.Info($"mucatalog: skipping update {row.UpdateId} ({row.Title}): it is built for {details.Architecture}, not {architecture}.");
            }

            refused.Add((row.Version, row.SizeBytes));
        }

        return null;
    }

    private async Task<MuCatalogDetails?> FetchDetailsAsync(string updateId, SemaphoreSlim gate, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ReadDetailsAsync(_http, _log, updateId, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Reads one update's details page. Failures and timeouts are logged and give null.</summary>
    internal static async Task<MuCatalogDetails?> ReadDetailsAsync(HttpClient http, IAppLog log, string updateId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(QueryTimeout);
        try
        {
            var html = await WindowsHttp.GetStringAsync(http, DetailsUrl(updateId), timeout.Token).ConfigureAwait(false);
            return MuCatalogDetails.Parse(html);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log.Warn($"mucatalog: the details of update {updateId} took too long and were skipped.");
            return null;
        }
        catch (HttpRequestException ex)
        {
            log.Warn($"mucatalog: could not read the details of update {updateId}: {ex.Message}");
            return null;
        }
    }

    /// <summary>One search. Failures and timeouts are logged and give null, so one bad search skips only its device.</summary>
    private async Task<IReadOnlyList<MuCatalogRow>?> SearchAsync(string query, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(QueryTimeout);
        try
        {
            var html = await WindowsHttp.GetStringAsync(_http, SearchUrl(query), timeout.Token).ConfigureAwait(false);
            if (MuCatalogSearchParser.ErrorNumber(html) is { } error)
            {
                _log.Warn($"mucatalog: the search for {query} failed: the catalog answered with its error page (error {error}).");
                return null;
            }

            return MuCatalogSearchParser.Parse(html);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _log.Warn($"mucatalog: the search for {query} took longer than {QueryTimeout.TotalSeconds:0} seconds and was skipped.");
            return null;
        }
        catch (HttpRequestException ex)
        {
            _log.Warn($"mucatalog: the search for {query} failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Asks DownloadDialog.aspx for the file behind one update. Failures and timeouts are logged and give null.
    /// </summary>
    internal static async Task<MuCatalogDownload?> ResolveDownloadAsync(HttpClient http, IAppLog log, string updateId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(QueryTimeout);
        try
        {
            using var request = WindowsHttp.Create(http, HttpMethod.Post, new Uri(BaseUrl + "DownloadDialog.aspx"));
            request.Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("updateIDs", MuCatalogDownloadDialog.UpdateIdsJson(updateId))]);
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var html = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var download = MuCatalogDownloadDialog.Parse(html);
            if (download is null)
            {
                log.Warn($"mucatalog: no download link was listed for update {updateId}.");
            }

            return download;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log.Warn($"mucatalog: looking up the download for update {updateId} timed out.");
            return null;
        }
        catch (HttpRequestException ex)
        {
            log.Warn($"mucatalog: looking up the download for update {updateId} failed: {ex.Message}");
            return null;
        }
    }
}
