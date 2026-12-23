using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// Keeps downloaded vendor catalogs on disk so a rescan within <see cref="MaxAge"/> (24 hours)
/// does not download them again. Files are written to a temporary name first, so a cancelled
/// download never leaves a half-written catalog behind. An expired copy is checked with the
/// server's ETag or date first and only downloaded again when it changed. Catalogs not used for
/// <see cref="MaxUnusedAge"/>, and the oldest ones past <see cref="MaxTotalBytes"/>, are deleted.
/// </summary>
public sealed class CatalogCache
{
    /// <summary>Sidecar next to each cached file holding the server's ETag and date. Marks the files this cache owns.</summary>
    internal const string MetaSuffix = ".meta";

    private const string PartialSuffix = ".partial";

    /// <summary>
    /// One lock per cached file, shared by every cache instance in the process, so a scan and a search
    /// (or two searches) asking for the same catalog download it once instead of fighting over it.
    /// An entry is removed when nobody holds or waits for it, so the table doesn't grow with every model searched.
    /// </summary>
    private static readonly Dictionary<string, FileGate> FileLocks = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Lock FileLocksGate = new();

    /// <summary>Cache folders already tidied in this process.</summary>
    private static readonly HashSet<string> PrunedRoots = new(StringComparer.OrdinalIgnoreCase);

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly HttpClient _http;
    private readonly string _root;
    private readonly TimeProvider _time;

    public CatalogCache(HttpClient http, string cacheDirectory, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        _http = http;
        _root = Path.GetFullPath(cacheDirectory);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>How long a cached catalog stays valid.</summary>
    public static TimeSpan MaxAge { get; } = TimeSpan.FromHours(24);

    /// <summary>A cached catalog not used for this long is deleted.</summary>
    public static TimeSpan MaxUnusedAge { get; } = TimeSpan.FromDays(30);

    /// <summary>Above this total, expired catalogs are deleted oldest first.</summary>
    public static long MaxTotalBytes { get; } = 256L * 1024 * 1024;

    /// <summary>A timestamp further ahead than this (the clock was moved back) is not trusted.</summary>
    internal static TimeSpan ClockSkew { get; } = TimeSpan.FromHours(1);

    /// <summary>Locks currently held or waited for on files under <paramref name="directory"/>. For tests.</summary>
    internal static int LocksHeldUnder(string directory)
    {
        var prefix = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        lock (FileLocksGate)
        {
            return FileLocks.Keys.Count(k => k.StartsWith(prefix, PathComparison));
        }
    }

    /// <summary>
    /// Returns the local path of <paramref name="url"/>, downloading it when there is no cached copy
    /// younger than 24 hours. When <paramref name="expectedSha256"/> is given the file must match it.
    /// </summary>
    /// <param name="url">Catalog address.</param>
    /// <param name="cacheKey">Relative path inside the cache folder, e.g. "hp/platformList.cab".</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="expectedSha256">Optional SHA-256 (hex) the file must have.</param>
    public async Task<string> GetFileAsync(Uri url, string cacheKey, CancellationToken ct, string? expectedSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        var path = PathFor(cacheKey);
        PruneOnce();
        var gate = await AcquireAsync(path, ct).ConfigureAwait(false);
        try
        {
            return await GetFileLockedAsync(url, path, ct, expectedSha256).ConfigureAwait(false);
        }
        finally
        {
            Release(path, gate);
        }
    }

    /// <summary>
    /// Forgets the cached copy of <paramref name="cacheKey"/>, e.g. after it turned out to be damaged,
    /// so the next <see cref="GetFileAsync"/> downloads it again.
    /// </summary>
    public async Task InvalidateAsync(string cacheKey, CancellationToken ct)
    {
        var path = PathFor(cacheKey);
        var gate = await AcquireAsync(path, ct).ConfigureAwait(false);
        try
        {
            TryDelete(path);
            TryDelete(path + MetaSuffix);
        }
        finally
        {
            Release(path, gate);
        }
    }

    /// <summary>
    /// Deletes catalogs this cache downloaded that weren't used for <see cref="MaxUnusedAge"/>, then expired ones
    /// oldest first while the total is above <see cref="MaxTotalBytes"/>, and leftover temporary files. Files in
    /// use and files other code put in the folder (extracted catalogs) are left alone. Returns how many were deleted.
    /// </summary>
    public int Prune() => Prune(MaxUnusedAge, MaxTotalBytes);

    internal int Prune(TimeSpan maxUnusedAge, long maxTotalBytes)
    {
        if (!Directory.Exists(_root))
        {
            return 0;
        }

        var now = _time.GetUtcNow().UtcDateTime;
        var deleted = 0;
        try
        {
            foreach (var partial in Directory.EnumerateFiles(_root, "*" + PartialSuffix, SearchOption.AllDirectories))
            {
                if (now - File.GetLastWriteTimeUtc(partial) > TimeSpan.FromHours(1) && TryDelete(partial))
                {
                    deleted++;
                }
            }

            var files = Directory.EnumerateFiles(_root, "*" + MetaSuffix, SearchOption.AllDirectories)
                .Select(meta => new FileInfo(meta[..^MetaSuffix.Length]))
                .Where(f => f.Exists)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            long total = 0;
            foreach (var file in files)
            {
                total += file.Length;
                var age = now - file.LastWriteTimeUtc;
                var remove = age > maxUnusedAge || (total > maxTotalBytes && !IsFresh(file.FullName));
                if (remove && !IsLocked(file.FullName) && TryDelete(file.FullName))
                {
                    TryDelete(file.FullName + MetaSuffix);
                    total -= file.Length;
                    deleted++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: tried again next time the app starts.
        }

        return deleted;
    }

    private void PruneOnce()
    {
        lock (PrunedRoots)
        {
            if (!PrunedRoots.Add(_root))
            {
                return;
            }
        }

        Prune();
    }

    private async Task<string> GetFileLockedAsync(Uri url, string path, CancellationToken ct, string? expectedSha256)
    {
        if (IsFresh(path) && (expectedSha256 is null || await HashMatchesAsync(path, expectedSha256, ct).ConfigureAwait(false)))
        {
            return path;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // An expired copy is first checked with the server, which answers 304 when it hasn't changed.
        var validators = File.Exists(path) && new FileInfo(path).Length > 0 ? ReadValidators(path) : default;
        if (validators != default && await RevalidateAsync(url, path, validators, ct).ConfigureAwait(false)
            && (expectedSha256 is null || await HashMatchesAsync(path, expectedSha256, ct).ConfigureAwait(false)))
        {
            return path;
        }

        // Unique per download, so two copies of the app fetching the same catalog never share a temporary file.
        var partial = $"{path}.{Guid.NewGuid():N}{PartialSuffix}";
        try
        {
            Validators received;
            using (var request = WindowsHttp.Get(_http, url))
            using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                {
                    throw new HttpRequestException(
                        $"Could not download {url}: the server answered {(int)response.StatusCode} {response.ReasonPhrase}.",
                        null,
                        response.StatusCode);
                }

                received = new Validators(response.Headers.ETag?.ToString(), response.Content.Headers.LastModified);
                var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using (source.ConfigureAwait(false))
                {
                    var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    await using (target.ConfigureAwait(false))
                    {
                        await source.CopyToAsync(target, ct).ConfigureAwait(false);
                    }
                }
            }

            if (expectedSha256 is not null && !await HashMatchesAsync(partial, expectedSha256, ct).ConfigureAwait(false))
            {
                throw new InvalidDataException($"The catalog downloaded from {url} is damaged or was changed: its SHA-256 does not match the expected value.");
            }

            await MoveIntoPlaceAsync(partial, path, ct).ConfigureAwait(false);
            Touch(path);
            WriteValidators(path, received);
            return path;
        }
        finally
        {
            TryDelete(partial);
        }
    }

    /// <summary>Sends a conditional request. True when the server says the cached copy is still current.</summary>
    private async Task<bool> RevalidateAsync(Uri url, string path, Validators validators, CancellationToken ct)
    {
        using var request = WindowsHttp.Get(_http, url);
        if (validators.ETag is not null && EntityTagHeaderValue.TryParse(validators.ETag, out var etag))
        {
            request.Headers.IfNoneMatch.Add(etag);
        }
        else if (validators.LastModified is { } lastModified)
        {
            request.Headers.IfModifiedSince = lastModified;
        }
        else
        {
            return false;
        }

        // Only the headers are read here; a changed catalog is downloaded by the normal path, which keeps it simple.
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NotModified)
        {
            return false;
        }

        Touch(path);
        return true;
    }

    /// <summary>
    /// True when <paramref name="path"/> exists, isn't empty and was written less than 24 hours ago.
    /// A timestamp up to an hour ahead (clock adjustments) still counts; further ahead it is not trusted.
    /// </summary>
    internal bool IsFresh(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length == 0)
        {
            return false;
        }

        var age = _time.GetUtcNow().UtcDateTime - file.LastWriteTimeUtc;
        return age < MaxAge && age > -ClockSkew;
    }

    /// <summary>Maps a cache key to a file under the cache folder, refusing keys that escape it.</summary>
    internal string PathFor(string cacheKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheKey);
        var full = Path.GetFullPath(Path.Combine(_root, cacheKey));
        var rootWithSlash = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSlash, PathComparison))
        {
            throw new ArgumentException($"The cache key \"{cacheKey}\" points outside the cache folder.", nameof(cacheKey));
        }

        return full;
    }

    internal static async Task<bool> HashMatchesAsync(string path, string expectedHex, CancellationToken ct)
    {
        var stream = File.OpenRead(path);
        await using (stream.ConfigureAwait(false))
        {
            var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
            return string.Equals(Convert.ToHexString(hash), expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static async Task<FileGate> AcquireAsync(string path, CancellationToken ct)
    {
        FileGate gate;
        lock (FileLocksGate)
        {
            if (!FileLocks.TryGetValue(path, out var existing))
            {
                existing = new FileGate();
                FileLocks[path] = existing;
            }

            gate = existing;
            gate.Users++;
        }

        try
        {
            await gate.Semaphore.WaitAsync(ct).ConfigureAwait(false);
            return gate;
        }
        catch
        {
            Forget(path, gate);
            throw;
        }
    }

    private static void Release(string path, FileGate gate)
    {
        gate.Semaphore.Release();
        Forget(path, gate);
    }

    private static void Forget(string path, FileGate gate)
    {
        lock (FileLocksGate)
        {
            if (--gate.Users == 0)
            {
                FileLocks.Remove(path);
            }
        }
    }

    private static bool IsLocked(string path)
    {
        lock (FileLocksGate)
        {
            return FileLocks.ContainsKey(path);
        }
    }

    /// <summary>Replaces the cached file, retrying briefly while another program (expand.exe, a second copy of the app) reads it.</summary>
    private static async Task MoveIntoPlaceAsync(string partial, string path, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(partial, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Marks the file as checked now, by this cache's clock, which is what freshness is measured with.</summary>
    private void Touch(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, _time.GetUtcNow().UtcDateTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Then it is simply checked again sooner.
        }
    }

    private static Validators ReadValidators(string path)
    {
        try
        {
            var meta = path + MetaSuffix;
            if (!File.Exists(meta))
            {
                return default;
            }

            string? etag = null;
            DateTimeOffset? lastModified = null;
            foreach (var line in File.ReadLines(meta))
            {
                if (line.StartsWith("etag: ", StringComparison.Ordinal))
                {
                    etag = line[6..];
                }
                else if (line.StartsWith("last-modified: ", StringComparison.Ordinal)
                    && DateTimeOffset.TryParse(line[15..], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                {
                    lastModified = date;
                }
            }

            return new Validators(etag, lastModified);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private static void WriteValidators(string path, Validators validators)
    {
        var lines = new List<string>();
        if (validators.ETag is not null)
        {
            lines.Add("etag: " + validators.ETag);
        }

        if (validators.LastModified is { } date)
        {
            lines.Add("last-modified: " + date.ToString("O", CultureInfo.InvariantCulture));
        }

        try
        {
            // Written even when empty: it also marks the file as one this cache may delete when tidying up.
            File.WriteAllLines(path + MetaSuffix, lines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without it the next expired check downloads in full.
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
        }
        catch (IOException)
        {
            // Best effort: a stale temporary file is removed by the next tidy-up.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }

        return false;
    }

    private readonly record struct Validators(string? ETag, DateTimeOffset? LastModified);

    private sealed class FileGate
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int Users { get; set; }
    }
}
