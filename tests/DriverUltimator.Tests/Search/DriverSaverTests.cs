using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.Search;

public class DriverSaverTests
{
    private static DriverOffer Offer(string fileName, string? signer = "HP Inc.") => new()
    {
        SourceId = "hp",
        SourceName = "HP official catalog",
        Title = "Intel WLAN Driver",
        Version = "23.110.0.5",
        Download = new DownloadSpec { Url = new Uri("https://ftp.hp.com/pub/softpaq/" + fileName), FileName = fileName, ExpectedSigner = signer },
        Install = new InstallSpec { Method = InstallMethod.HpSoftPaq },
    };

    /// <summary>Writes a small file, or throws what a failed download throws.</summary>
    private sealed class FakeDownloader(Exception? failWith = null) : IDownloader
    {
        public Task<string> DownloadAsync(DownloadSpec spec, string destinationDirectory, IProgress<DownloadProgress>? progress, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (failWith is not null)
            {
                throw failWith;
            }

            var path = Path.Combine(destinationDirectory, spec.FileName);
            File.WriteAllText(path, "package");
            progress?.Report(new DownloadProgress(7, 7));
            return Task.FromResult(path);
        }
    }

    private sealed class FakeSignatures(bool valid, bool supported = true) : ISignatureVerifier
    {
        public bool IsSupported => supported;

        public SignatureResult Verify(string filePath, string? expectedSigner) =>
            valid ? new SignatureResult(true, expectedSigner, null) : new SignatureResult(false, "Someone Else", "The signer is Someone Else, not HP Inc.");
    }

    [Fact]
    public async Task A_verified_package_is_saved_with_its_signer()
    {
        using var dir = new TempDir();
        var saver = new DriverSaver(new FakeDownloader(), new FakeSignatures(valid: true), new ListLog());

        var saved = Assert.Single(await saver.SaveAsync([Offer("sp158000.exe")], dir.Path, null, null, CancellationToken.None));

        Assert.True(saved.Succeeded);
        Assert.Equal("HP Inc.", saved.Signer);
        Assert.True(File.Exists(saved.FilePath));
    }

    [Fact]
    public async Task A_package_with_a_bad_signature_is_deleted_and_reported()
    {
        using var dir = new TempDir();
        var saver = new DriverSaver(new FakeDownloader(), new FakeSignatures(valid: false), new ListLog());

        var saved = Assert.Single(await saver.SaveAsync([Offer("sp158000.exe")], dir.Path, null, null, CancellationToken.None));

        Assert.False(saved.Succeeded);
        Assert.Contains("signature", saved.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(dir.Path, "sp158000.exe")));
    }

    [Fact]
    public async Task Files_that_are_not_signed_by_design_skip_the_signature_check()
    {
        using var dir = new TempDir();
        var saver = new DriverSaver(new FakeDownloader(), new FakeSignatures(valid: false), new ListLog());

        var saved = Assert.Single(await saver.SaveAsync([Offer("readme.txt")], dir.Path, null, null, CancellationToken.None));

        Assert.True(saved.Succeeded);
        Assert.Null(saved.Signer);
    }

    [Fact]
    public async Task A_checksum_mismatch_is_explained()
    {
        using var dir = new TempDir();
        var saver = new DriverSaver(new FakeDownloader(new InvalidDataException("SHA-256 mismatch")), new FakeSignatures(valid: true), new ListLog());

        var saved = Assert.Single(await saver.SaveAsync([Offer("sp158000.exe")], dir.Path, null, null, CancellationToken.None));

        Assert.False(saved.Succeeded);
        Assert.Contains("checksum", saved.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_failure_does_not_stop_the_rest()
    {
        using var dir = new TempDir();
        var saver = new DriverSaver(new FakeDownloader(), new FakeSignatures(valid: true), new ListLog());
        var noDownload = Offer("x.exe") with { Download = null };

        var saved = await saver.SaveAsync([noDownload, Offer("sp158000.exe")], dir.Path, null, null, CancellationToken.None);

        Assert.False(saved[0].Succeeded);
        Assert.True(saved[1].Succeeded);
    }

    [Fact]
    public async Task Cancelling_stops_before_the_next_package()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var saver = new DriverSaver(new FakeDownloader(), new FakeSignatures(valid: true), new ListLog());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saver.SaveAsync([Offer("sp158000.exe")], dir.Path, null, null, cts.Token));
        Assert.Empty(Directory.GetFiles(dir.Path));
    }
}
