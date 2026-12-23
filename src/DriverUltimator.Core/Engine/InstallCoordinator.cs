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
/// Before the first firmware update, BitLocker on the Windows drive is paused for one restart, because a
/// BIOS or firmware update can otherwise make the next start ask for the recovery key.
/// </summary>
public sealed class InstallCoordinator(
    IDownloader downloader,
    ISignatureVerifier signatures,
    IDriverInstaller installer,
    IRestorePointService restorePoints,
    IAppLog log,
    IBitLockerService? bitLocker = null)
{
    private readonly IBitLockerService bitLocker = bitLocker ?? NoBitLockerService.Instance;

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

        // Null until the first firmware update is reached; then whether firmware must be skipped.
        bool? firmwareBlocked = null;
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
            else if (IsFirmwareInstall(offer)
                && (firmwareBlocked ??= !await PrepareBitLockerAsync(status, ct).ConfigureAwait(false)))
            {
                result = new InstallResult(offer, InstallStage.Skipped, null, BitLockerSkippedMessage);
                log.Warn($"{offer.SourceId} '{offer.Title}' {offer.Version}: skipped because BitLocker could not be paused");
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

    /// <summary>Shown before firmware when BitLocker is on, or when its status could not be read.</summary>
    public const string RecoveryKeyMessage = "BitLocker is on. Have your recovery key ready before firmware updates: aka.ms/myrecoverykey";

    /// <summary>Shown once BitLocker is paused for the firmware.</summary>
    public const string BitLockerPausedMessage = "BitLocker is paused until the next restart, so the firmware update can finish";

    /// <summary>Shown for firmware that was not started because BitLocker could not be paused.</summary>
    public const string BitLockerSkippedMessage = "Skipped: BitLocker could not be paused, so this firmware update might lock the PC at the recovery screen. Pause BitLocker in Control Panel, then try again.";

    /// <summary>Firmware that this batch really flashes; a firmware offer that only opens a web page changes nothing.</summary>
    private static bool IsFirmwareInstall(DriverOffer offer) =>
        offer.Install.Method != InstallMethod.OpenUrl && InstallOrder.LooksLikeFirmware(offer);

    /// <summary>
    /// Runs once, just before the first firmware update. Returns false only when BitLocker is on and could not be
    /// paused, so the firmware must be skipped. An unreadable status warns and lets the firmware go ahead, as before
    /// this check existed. Never throws: every failure here is logged and reported instead.
    /// </summary>
    private async Task<bool> PrepareBitLockerAsync(IProgress<string>? status, CancellationToken ct)
    {
        if (!bitLocker.IsSupported)
        {
            return true;
        }

        BitLockerProtection protection;
        try
        {
            protection = await bitLocker.GetProtectionAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The firmware install sees the same token and stops before changing anything.
            return true;
        }
        catch (Exception ex)
        {
            log.Error("Reading the BitLocker status failed", ex);
            protection = BitLockerProtection.Unknown;
        }

        switch (protection)
        {
            case BitLockerProtection.Off:
                log.Info("BitLocker is not protecting the Windows drive; nothing to pause before firmware");
                return true;
            case BitLockerProtection.Unknown:
                log.Warn("BitLocker status could not be read (administrator rights or WMI); firmware goes ahead without pausing it");
                status?.Report(RecoveryKeyMessage);
                return true;
        }

        log.Info("BitLocker is on; pausing it until the next restart before firmware");
        status?.Report(RecoveryKeyMessage);
        bool suspended;
        try
        {
            suspended = await bitLocker.SuspendForOneRestartAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return true;
        }
        catch (Exception ex)
        {
            log.Error("Pausing BitLocker failed", ex);
            suspended = false;
        }

        if (!suspended)
        {
            log.Warn("BitLocker could not be paused; firmware updates in this batch are skipped");
            return false;
        }

        log.Info("BitLocker is paused until the next restart");
        status?.Report(BitLockerPausedMessage);
        return true;
    }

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
