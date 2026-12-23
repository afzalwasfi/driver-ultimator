using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// Keeps downloaded vendor catalogs on disk so a rescan within <see cref="MaxAge"/> (24 hours)
/// does not download them again. Files are written to a temporary name first, so a cancelled
/// download never leaves a half-written catalog behind.
/// </summary>
public sealed class CatalogCache
{
    /// <summary>
    /// One lock per cached file, shared by every cache instance in the process, so a scan and a search
    /// (or two searches) asking for the same catalog download it once instead of fighting over it.
    /// </summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileLocks = new(StringComparer.OrdinalIgnoreCase);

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
        var gate = FileLocks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await GetFileLockedAsync(url, path, ct, expectedSha256).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<string> GetFileLockedAsync(Uri url, string path, CancellationToken ct, string? expectedSha256)
    {
        if (IsFresh(path) && (expectedSha256 is null || await HashMatchesAsync(path, expectedSha256, ct).ConfigureAwait(false)))
        {
            return path;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var partial = path + ".partial";
        try
        {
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

                var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using (source.ConfigureAwait(false))
                {
                    var target = File.Create(partial);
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

            File.Move(partial, path, overwrite: true);
            return path;
        }
        finally
        {
            TryDelete(partial);
        }
    }

    /// <summary>True when <paramref name="path"/> exists and was written less than 24 hours ago.</summary>
    internal bool IsFresh(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var age = _time.GetUtcNow().UtcDateTime - File.GetLastWriteTimeUtc(path);
        // A timestamp slightly in the future (clock adjustments) still counts as fresh.
        return age < MaxAge && age > -MaxAge;
    }

    /// <summary>Maps a cache key to a file under the cache folder, refusing keys that escape it.</summary>
    internal string PathFor(string cacheKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheKey);
        var full = Path.GetFullPath(Path.Combine(_root, cacheKey));
        var rootWithSlash = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSlash, StringComparison.OrdinalIgnoreCase))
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

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best effort: a stale .partial file is overwritten next time.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }
}
