using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Search;

/// <summary>
/// Saves found driver packages to a folder without installing them, with the same checks as an
/// install: the vendor checksum, and on Windows the digital signature and its signer. Each package is
/// downloaded into a hidden folder of its own inside the target folder and moved in only once it has
/// passed, so the folder never holds a partial or unchecked file, even after Stop, and two packages
/// that share a file name never overwrite each other or a file that was already there.
/// </summary>
public sealed class DriverSaver(IDownloader downloader, ISignatureVerifier signatures, IAppLog log)
{
    private const string StagingPrefix = ".partial-";
    private const int MaxNameTries = 1000;

    /// <summary>
    /// Saves each package in turn. Cancelling stops the current download and skips the rest; packages
    /// already saved stay, and each was already reported through <paramref name="completed"/>.
    /// Results come back in the order given, one for each offer, holding that same offer. A package
    /// that fails never stops the rest; only a folder that can't be created throws.
    /// </summary>
    public async Task<IReadOnlyList<SavedDriver>> SaveAsync(
        IReadOnlyList<DriverOffer> offers,
        string folder,
        IProgress<(DriverOffer Offer, double? Fraction)>? progress,
        IProgress<SavedDriver>? completed,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(offers);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(folder);
        var results = new List<SavedDriver>(offers.Count);
        foreach (var offer in offers)
        {
            ct.ThrowIfCancellationRequested();
            var result = await SaveOneAsync(offer, folder, progress, ct).ConfigureAwait(false);
            log.Info(result.Succeeded
                ? $"Saved {offer.SourceId} '{offer.Title}' {offer.Version} to {result.FilePath}"
                : $"Could not save {offer.SourceId} '{offer.Title}' {offer.Version}: {result.Error}");
            results.Add(result);
            completed?.Report(result);
        }

        return results;
    }

    private async Task<SavedDriver> SaveOneAsync(
        DriverOffer offer, string folder, IProgress<(DriverOffer Offer, double? Fraction)>? progress, CancellationToken ct)
    {
        if (offer.Download is not { } download)
        {
            return Failed(offer, "This package has no download. Open its page to get it from the maker.");
        }

        // Reported straight through, not via Progress<T>, so fractions arrive in order and before the result.
        var report = new OfferProgress(offer, progress);
        string? staging = null;
        try
        {
            HttpDownloader.ValidateFileName(download.FileName);
            report.Report(0);
            var target = Path.Combine(folder, download.FileName);

            // Saved before and still matching the maker's checksum: check its signature again and keep it.
            if (ExpectedHash.From(download) is { } expected && File.Exists(target) && await expected.MatchesFileAsync(target, ct).ConfigureAwait(false))
            {
                var (keptSigner, keptError) = CheckSignature(target, download);
                if (keptError is not null)
                {
                    return Failed(offer, $"The copy already in the folder has a digital signature that didn't check out, so it was left as it was. {keptError}");
                }

                report.Report(1);
                return new SavedDriver(offer, target, keptSigner, null);
            }

            staging = CreateStagingFolder(folder);
            var file = await downloader.DownloadAsync(download, staging, report, ct).ConfigureAwait(false);
            var (signer, error) = CheckSignature(file, download);
            if (error is not null)
            {
                return Failed(offer, $"Its digital signature didn't check out, so it was deleted. {error}");
            }

            var saved = await PlaceAsync(file, target, ct).ConfigureAwait(false);
            report.Report(1);
            return new SavedDriver(offer, saved, signer, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            return Failed(offer, $"The download didn't match the maker's checksum, so it was deleted. {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            return Failed(offer, ex.StatusCode is null
                ? $"The download failed. {ex.Message} Check your internet connection and try again."
                : $"The download failed. {ex.Message}");
        }
        catch (IOException ex) when (IsDiskFull(ex))
        {
            return Failed(offer, $"There isn't enough space on the disk to save it in {folder}. Free some space or choose another folder.");
        }
        catch (IOException ex) when (ex.InnerException is HttpRequestException or TimeoutException or OperationCanceledException or IOException)
        {
            // The downloader gave up after its retries; the network is to blame, not the folder.
            return Failed(offer, $"The download failed. {ex.Message}");
        }
        catch (IOException ex)
        {
            return Failed(offer, $"It couldn't be saved to {folder}. {ex.Message}");
        }
        catch (UnauthorizedAccessException)
        {
            return Failed(offer, $"Driver Ultimator isn't allowed to save to {folder}. Choose another folder.");
        }
        catch (ArgumentException ex)
        {
            log.Warn($"Refused to save {offer.SourceId} '{offer.Title}': {ex.Message}");
            return Failed(offer, "The maker's catalog gives this package a file name that can't be used safely, so it wasn't saved.");
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            return Failed(offer, "The download failed: the server took too long to answer. Check your internet connection and try again.");
        }
        catch (Exception ex)
        {
            log.Error($"Saving {offer.SourceId} '{offer.Title}' failed", ex);
            return Failed(offer, $"It couldn't be saved. {ex.Message}");
        }
        finally
        {
            if (staging is not null)
            {
                TryDeleteFolder(staging);
            }
        }
    }

    private static SavedDriver Failed(DriverOffer offer, string error) => new(offer, null, null, error);

    /// <summary>The signer, or why the signature failed; neither when this file type or platform isn't checked.</summary>
    private (string? Signer, string? Error) CheckSignature(string file, DownloadSpec download)
    {
        if (!signatures.IsSupported || !InstallCoordinator.RequiresSignature(file))
        {
            return (null, null);
        }

        var sig = signatures.Verify(file, download.ExpectedSigner);
        return sig.IsValid ? (sig.Signer, null) : (null, sig.Error ?? "The signature is not valid.");
    }

    /// <summary>
    /// A new hidden folder in <paramref name="folder"/>, on the same disk so the finished file moves in
    /// at once. One per package, so saves running side by side never share a partial file.
    /// </summary>
    private static string CreateStagingFolder(string folder)
    {
        var path = Path.Combine(folder, StagingPrefix + Guid.NewGuid().ToString("N")[..12]);
        var info = Directory.CreateDirectory(path);
        if (OperatingSystem.IsWindows())
        {
            info.Attributes |= FileAttributes.Hidden;
        }

        return path;
    }

    /// <summary>
    /// Moves the checked file to <paramref name="target"/>. When a file of that name is already there,
    /// an identical one is kept as it is and a different one is left alone: the new file is saved as
    /// "name (2).ext", "name (3).ext" and so on.
    /// </summary>
    private static async Task<string> PlaceAsync(string file, string target, CancellationToken ct)
    {
        var folder = Path.GetDirectoryName(target) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(target);
        var extension = Path.GetExtension(target);
        for (var n = 1; n <= MaxNameTries; n++)
        {
            var candidate = n == 1 ? target : Path.Combine(folder, $"{stem} ({n}){extension}");
            if (File.Exists(candidate))
            {
                if (await SameContentAsync(file, candidate, ct).ConfigureAwait(false))
                {
                    return candidate;
                }

                continue;
            }

            try
            {
                File.Move(file, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate))
            {
                // Another save put a file there just now: look at it on the next pass.
                n--;
            }
        }

        throw new IOException($"There are already {MaxNameTries} files named like {Path.GetFileName(target)}.");
    }

    private static async Task<bool> SameContentAsync(string a, string b, CancellationToken ct)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length)
        {
            return false;
        }

        const int bufferSize = 81920;
        var first = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, useAsync: true);
        await using (first.ConfigureAwait(false))
        {
            var second = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, useAsync: true);
            await using (second.ConfigureAwait(false))
            {
                var left = new byte[bufferSize];
                var right = new byte[bufferSize];
                while (true)
                {
                    var read = await first.ReadAtLeastAsync(left, bufferSize, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                    var readRight = await second.ReadAtLeastAsync(right, bufferSize, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                    if (read != readRight || !left.AsSpan(0, read).SequenceEqual(right.AsSpan(0, readRight)))
                    {
                        return false;
                    }

                    if (read == 0)
                    {
                        return true;
                    }
                }
            }
        }
    }

    private static bool IsDiskFull(IOException ex) =>
        ex.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027);

    private void TryDeleteFolder(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"Could not delete the partial download folder {path}: {ex.Message}");
        }
    }

    /// <summary>Passes one package's download progress on as a fraction from 0 to 1, synchronously.</summary>
    private sealed class OfferProgress(DriverOffer offer, IProgress<(DriverOffer Offer, double? Fraction)>? progress) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => Report(value.Fraction);

        public void Report(double? fraction) => progress?.Report((offer, fraction is { } f ? Math.Clamp(f, 0, 1) : null));
    }
}
