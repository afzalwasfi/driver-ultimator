using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Search;

/// <summary>
/// Saves found driver packages to a folder without installing them, with the same checks as an
/// install: the vendor checksum, and on Windows the digital signature and its signer. A file that
/// fails a check is deleted, so the folder only ever holds verified packages.
/// </summary>
public sealed class DriverSaver(IDownloader downloader, ISignatureVerifier signatures, IAppLog log)
{
    /// <summary>
    /// Saves each package in turn. Cancelling stops the current download and skips the rest; packages
    /// already saved stay, and each was already reported through <paramref name="completed"/>.
    /// Results come back in the order given.
    /// </summary>
    public async Task<IReadOnlyList<SavedDriver>> SaveAsync(
        IReadOnlyList<DriverOffer> offers,
        string folder,
        IProgress<(DriverOffer Offer, double? Fraction)>? progress,
        IProgress<SavedDriver>? completed,
        CancellationToken ct)
    {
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
            return new SavedDriver(offer, null, null, "This package has no download. Open its page to get it from the maker.");
        }

        string? file = null;
        try
        {
            progress?.Report((offer, 0));
            var perFile = new Progress<DownloadProgress>(p => progress?.Report((offer, p.Fraction)));
            file = await downloader.DownloadAsync(download, folder, perFile, ct).ConfigureAwait(false);

            string? signer = null;
            if (signatures.IsSupported && InstallCoordinator.RequiresSignature(file))
            {
                var sig = signatures.Verify(file, download.ExpectedSigner);
                if (!sig.IsValid)
                {
                    TryDelete(file);
                    return new SavedDriver(offer, null, null, $"Its digital signature didn't check out, so it was deleted. {sig.Error}");
                }

                signer = sig.Signer;
            }

            progress?.Report((offer, 1));
            return new SavedDriver(offer, file, signer, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (file is not null)
            {
                TryDelete(file);
            }

            throw;
        }
        catch (InvalidDataException ex)
        {
            return new SavedDriver(offer, null, null, $"The download didn't match the maker's checksum, so it was deleted. {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            return new SavedDriver(offer, null, null, $"The download failed. {ex.Message} Check your internet connection and try again.");
        }
        catch (IOException ex)
        {
            return new SavedDriver(offer, null, null, $"It couldn't be saved to {folder}. {ex.Message}");
        }
        catch (UnauthorizedAccessException)
        {
            return new SavedDriver(offer, null, null, $"Driver Ultimator isn't allowed to save to {folder}. Choose another folder.");
        }
    }

    private void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"Could not delete {file}: {ex.Message}");
        }
    }
}
