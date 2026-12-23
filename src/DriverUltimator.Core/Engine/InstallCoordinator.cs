using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Engine;

/// <summary>
/// Installs a batch of offers one at a time: restore point first (Windows), then for each offer
/// download, verify hash and signature, install. One failure never stops the rest of the batch.
/// Cancelling stops after the current driver: a download can be interrupted, but an installer that
/// has started always runs to the end, because killing one halfway can leave a device without a
/// working driver (or a half-flashed firmware). Offers that were not reached come back as
/// <see cref="InstallStage.Skipped"/>, so the result always has one entry per offer.
/// </summary>
public sealed class InstallCoordinator(
    IDownloader downloader,
    ISignatureVerifier signatures,
    IDriverInstaller installer,
    IRestorePointService restorePoints,
    IAppLog log)
{
    public async Task<IReadOnlyList<InstallResult>> InstallAsync(
        IReadOnlyList<DriverOffer> offers,
        bool createRestorePoint,
        IProgress<InstallProgress>? progress,
        IProgress<string>? status,
        CancellationToken ct)
    {
        var results = new List<InstallResult>(offers.Count);
        if (offers.Count == 0)
        {
            return results;
        }

        if (createRestorePoint && restorePoints.IsSupported && offers.Any(o => o.Install.Method != InstallMethod.OpenUrl))
        {
            status?.Report("Creating a restore point");
            bool created;
            try
            {
                created = await restorePoints.CreateAsync("Driver Ultimator: before driver updates", ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                created = false;
            }
            catch (Exception ex)
            {
                // A restore point is a safety net, not a requirement: its failure must not stop the drivers.
                log.Error("Creating a restore point failed", ex);
                created = false;
            }

            log.Info(created ? "Restore point created" : "Restore point was not created");
            status?.Report(created ? "Restore point created" : "Windows did not create a restore point. Continuing.");
        }

        var batchDir = Path.Combine(AppPaths.DownloadDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(batchDir);

        // One vendor package often covers several devices (e.g. a chipset utility for 7 controllers).
        // Install each package once and report the same result for every device it covers.
        var done = new Dictionary<string, InstallResult>(StringComparer.OrdinalIgnoreCase);
        var stopped = false;
        foreach (var offer in InstallOrder.Sort(offers))
        {
            var key = PackageKey(offer);
            if (done.TryGetValue(key, out var earlier))
            {
                var shared = earlier with { Offer = offer };
                progress?.Report(new InstallProgress(offer, shared.Stage, 1, shared.Message));
                results.Add(shared);
                continue;
            }

            if (!stopped && ct.IsCancellationRequested)
            {
                stopped = true;
                log.Info("Install stopped by the user; the remaining drivers were not started");
            }

            InstallResult result;
            if (stopped)
            {
                result = new InstallResult(offer, InstallStage.Skipped, null, StoppedMessage);
            }
            else
            {
                status?.Report($"Installing {offer.Title}");
                result = await InstallOneAsync(offer, batchDir, progress, ct).ConfigureAwait(false);
                log.Info($"{offer.SourceId} '{offer.Title}' {offer.Version}: {result.Stage} (exit {result.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}) {result.Message}");
            }

            done[key] = result;
            progress?.Report(new InstallProgress(offer, result.Stage, 1, result.Message));
            results.Add(result);
        }

        return results;
    }

    /// <summary>Shown for drivers that were not started because the user stopped installing.</summary>
    public const string StoppedMessage = "Installing stopped before this driver.";

    private async Task<InstallResult> InstallOneAsync(DriverOffer offer, string batchDir, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        string? file = null;
        try
        {
            if (offer.Download is { } download)
            {
                progress?.Report(new InstallProgress(offer, InstallStage.Downloading, 0));
                var perOffer = new Progress<DownloadProgress>(p => progress?.Report(new InstallProgress(offer, InstallStage.Downloading, p.Fraction)));
                file = await downloader.DownloadAsync(download, batchDir, perOffer, ct).ConfigureAwait(false);

                progress?.Report(new InstallProgress(offer, InstallStage.Verifying));
                if (signatures.IsSupported && (RequiresSignature(file) || RunsDownloadedFile(offer.Install)))
                {
                    var sig = signatures.Verify(file, download.ExpectedSigner);
                    if (!sig.IsValid)
                    {
                        return new InstallResult(offer, InstallStage.Failed, null, $"Signature check failed: {sig.Error}");
                    }
                }
            }

            // Last point where stopping is safe: nothing on the PC has changed yet.
            if (ct.IsCancellationRequested)
            {
                return new InstallResult(offer, InstallStage.Skipped, null, StoppedMessage);
            }

            progress?.Report(new InstallProgress(offer, InstallStage.Installing));
            var workDir = Path.Combine(batchDir, WorkDirectoryName(offer));
            Directory.CreateDirectory(workDir);

            // Never pass the caller's token on: cancelling it would kill the installer halfway.
            return await installer.InstallAsync(offer, file, workDir, progress, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new InstallResult(offer, InstallStage.Skipped, null, StoppedMessage);
        }
        catch (Exception ex)
        {
            log.Error($"Install of {offer.Title} failed", ex);
            return new InstallResult(offer, InstallStage.Failed, null, ex.Message);
        }
    }

    /// <summary>Identifies the package an offer installs, so shared packages run only once.</summary>
    public static string PackageKey(DriverOffer offer) =>
        offer.Download?.Url.AbsoluteUri
        ?? (offer.Install.Command.Count > 0 ? string.Join(' ', offer.Install.Command) : null)
        ?? offer.Install.Url?.AbsoluteUri
        ?? $"{offer.SourceId}|{offer.Title}|{offer.Version}";

    /// <summary>Executables, cabinets and installer packages must carry a valid signature from the expected signer.</summary>
    internal static bool RequiresSignature(string file)
    {
        var ext = Path.GetExtension(file);
        return ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cab", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".msi", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Install methods that start the downloaded file itself as a program. Windows runs a program whatever its
    /// file name says (the name comes from the download URL), so these are checked even without an .exe extension.
    /// </summary>
    internal static bool RunsDownloadedFile(InstallSpec install) => install.Method switch
    {
        InstallMethod.SilentExe or InstallMethod.HpSoftPaq or InstallMethod.DellUpdatePackage or InstallMethod.NvidiaSetup => true,

        // The Lenovo extract command starts the downloaded file; without one the install command may use it as data.
        InstallMethod.LenovoPackage => !string.IsNullOrWhiteSpace(install.ExtractCommand),
        _ => false,
    };

    /// <summary>
    /// The folder a package is unpacked and logged in. Source and version alone are not unique (Dell versions
    /// such as "A00" repeat across packages, and one batch folder is shared by calls in the same second), and a
    /// shared folder let one package wipe another's unpacked files or overwrite its Dell log. A short hash of
    /// the package key keeps each package's folder its own.
    /// </summary>
    internal static string WorkDirectoryName(DriverOffer offer)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(PackageKey(offer)));
        return Sanitize(offer.SourceId + "-" + offer.Version) + "-" + Convert.ToHexStringLower(hash.AsSpan(0, 4));
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string([.. name.Select(c => invalid.Contains(c) ? '_' : c)]);
    }
}
