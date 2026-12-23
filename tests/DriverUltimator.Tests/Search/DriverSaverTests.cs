using System.Net;
using System.Security.Cryptography;
using System.Text;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.Search;

public class DriverSaverTests
{
    private static DriverOffer Offer(string fileName, string? signer = "HP Inc.", string? url = null, string? sha256 = null) => new()
    {
        SourceId = "hp",
        SourceName = "HP official catalog",
        Title = "Intel WLAN Driver",
        Version = "23.110.0.5",
        Download = new DownloadSpec
        {
            Url = new Uri(url ?? "https://ftp.hp.com/pub/softpaq/" + fileName),
            FileName = fileName,
            ExpectedSigner = signer,
            Sha256 = sha256,
        },
        Install = new InstallSpec { Method = InstallMethod.HpSoftPaq },
    };

    private static string Sha256Of(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// Writes a small file named as the catalog says (its text is the URL's last part unless
    /// <paramref name="content"/> says otherwise), or throws what a failed download throws.
    /// </summary>
    private sealed class FakeDownloader(Exception? failWith = null, Func<DownloadSpec, string>? content = null, Action<IProgress<DownloadProgress>?>? report = null) : IDownloader
    {
        public int Calls { get; private set; }

        public Task<string> DownloadAsync(DownloadSpec spec, string destinationDirectory, IProgress<DownloadProgress>? progress, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            if (failWith is not null)
            {
                throw failWith;
            }

            var path = Path.Combine(destinationDirectory, spec.FileName);
            File.WriteAllText(path, content?.Invoke(spec) ?? "package");
            if (report is not null)
            {
                report(progress);
            }
            else
            {
                progress?.Report(new DownloadProgress(7, 7));
            }

            return Task.FromResult(path);
        }
    }

    private sealed class FakeSignatures(bool valid, bool supported = true, Func<string, bool>? validFor = null, Exception? throws = null) : ISignatureVerifier
    {
        public bool IsSupported => supported;

        public SignatureResult Verify(string filePath, string? expectedSigner)
        {
            if (throws is not null)
            {
                throw throws;
            }

            var ok = validFor?.Invoke(File.ReadAllText(filePath)) ?? valid;
            return ok ? new SignatureResult(true, expectedSigner, null) : new SignatureResult(false, "Someone Else", "The signer is Someone Else, not HP Inc.");
        }
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    /// <summary>A UI thread that is busy: whatever is posted to it never runs while the test looks.</summary>
    private sealed class BusyContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }

    /// <summary>Sends a few bytes, then waits until the download is cancelled.</summary>
    private sealed class TrickleStream(TaskCompletionSource firstBytesSent) : Stream
    {
        private int _reads;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_reads++ == 0)
            {
                buffer.Span[..10].Fill(1);
                return 10;
            }

            firstBytesSent.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class TrickleHandler(TaskCompletionSource firstBytesSent) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = new StreamContent(new TrickleStream(firstBytesSent));
            content.Headers.ContentLength = 1000;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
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

    [Fact]
    public async Task A_package_that_fails_its_check_does_not_delete_an_earlier_package_with_the_same_name()
    {
        using var dir = new TempDir();
        var downloader = new FakeDownloader(content: spec => spec.Url.Segments[^2]);
        var saver = new DriverSaver(downloader, new FakeSignatures(valid: true, validFor: text => text != "bad/"), new ListLog());
        var good = Offer("driver.exe", url: "https://ftp.hp.com/good/driver.exe");
        var bad = Offer("driver.exe", url: "https://ftp.hp.com/bad/driver.exe");

        var saved = await saver.SaveAsync([good, bad], dir.Path, null, null, CancellationToken.None);

        Assert.True(saved[0].Succeeded);
        Assert.False(saved[1].Succeeded);
        Assert.Equal("good/", File.ReadAllText(saved[0].FilePath!));
        Assert.Equal(["driver.exe"], Directory.GetFileSystemEntries(dir.Path).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Two_different_packages_with_the_same_name_are_both_kept()
    {
        using var dir = new TempDir();
        var saver = new DriverSaver(new FakeDownloader(content: spec => spec.Url.Segments[^2]), new FakeSignatures(valid: true), new ListLog());

        var saved = await saver.SaveAsync(
            [Offer("driver.exe", url: "https://ftp.hp.com/a/driver.exe"), Offer("driver.exe", url: "https://ftp.hp.com/b/driver.exe")],
            dir.Path, null, null, CancellationToken.None);

        Assert.All(saved, s => Assert.True(s.Succeeded));
        Assert.Equal(Path.Combine(dir.Path, "driver.exe"), saved[0].FilePath);
        Assert.Equal(Path.Combine(dir.Path, "driver (2).exe"), saved[1].FilePath);
        Assert.Equal("a/", File.ReadAllText(saved[0].FilePath!));
        Assert.Equal("b/", File.ReadAllText(saved[1].FilePath!));
    }

    [Fact]
    public async Task The_same_package_saved_twice_is_one_file()
    {
        using var dir = new TempDir();
        var saver = new DriverSaver(new FakeDownloader(), new FakeSignatures(valid: true), new ListLog());

        var saved = await saver.SaveAsync([Offer("sp158000.exe"), Offer("sp158000.exe")], dir.Path, null, null, CancellationToken.None);

        Assert.All(saved, s => Assert.True(s.Succeeded));
        Assert.Equal(saved[0].FilePath, saved[1].FilePath);
        Assert.Single(Directory.GetFileSystemEntries(dir.Path));
    }

    [Fact]
    public async Task A_different_file_already_in_the_folder_is_not_overwritten()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "sp158000.exe"), "my own file");
        var saver = new DriverSaver(new FakeDownloader(), new FakeSignatures(valid: true), new ListLog());

        var saved = Assert.Single(await saver.SaveAsync([Offer("sp158000.exe")], dir.Path, null, null, CancellationToken.None));

        Assert.True(saved.Succeeded);
        Assert.Equal("my own file", File.ReadAllText(Path.Combine(dir.Path, "sp158000.exe")));
        Assert.Equal("package", File.ReadAllText(saved.FilePath!));
    }

    [Fact]
    public async Task A_matching_file_already_in_the_folder_is_checked_and_kept_without_downloading()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "sp158000.exe"), "package");
        var downloader = new FakeDownloader();
        var saver = new DriverSaver(downloader, new FakeSignatures(valid: true), new ListLog());

        var saved = Assert.Single(await saver.SaveAsync([Offer("sp158000.exe", sha256: Sha256Of("package"))], dir.Path, null, null, CancellationToken.None));

        Assert.True(saved.Succeeded);
        Assert.Equal("HP Inc.", saved.Signer);
        Assert.Equal(Path.Combine(dir.Path, "sp158000.exe"), saved.FilePath);
        Assert.Equal(0, downloader.Calls);
        Assert.Single(Directory.GetFileSystemEntries(dir.Path));
    }

    [Fact]
    public async Task Cancelling_a_download_leaves_no_partial_file_in_the_folder()
    {
        using var dir = new TempDir();
        var firstBytes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new TrickleHandler(firstBytes));
        var saver = new DriverSaver(new HttpDownloader(http, new ListLog()), new FakeSignatures(valid: true), new ListLog());
        using var cts = new CancellationTokenSource();

        var save = saver.SaveAsync([Offer("sp158000.exe")], dir.Path, null, null, cts.Token);
        await firstBytes.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFileSystemEntries(dir.Path));
    }

    [Fact]
    public async Task Cancelling_before_starting_does_not_create_the_folder()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var folder = Path.Combine(dir.Path, "EliteBook");
        var saver = new DriverSaver(new FakeDownloader(), new FakeSignatures(valid: true), new ListLog());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saver.SaveAsync([Offer("sp158000.exe")], folder, null, null, cts.Token));
        Assert.False(Directory.Exists(folder));
    }

    public static TheoryData<string, Exception, string, string?> Failures => new()
    {
        { "bad name", new ArgumentException("The download file name 'a:b.exe' is not a plain file name."), "file name", null },
        { "timeout", new OperationCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing."), "download failed", "saved to" },
        { "offline", new IOException("Could not download sp158000.exe after 4 attempts: No such host is known. Check your internet connection and try again.", new HttpRequestException("No such host is known.")), "download failed", "saved to" },
        { "gone", new HttpRequestException("The download link for sp158000.exe no longer works (HTTP 404).", null, HttpStatusCode.NotFound), "no longer works", "internet" },
        { "disk full", new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)), "space", null },
        { "surprise", new InvalidOperationException("Something odd."), "Something odd.", null },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Every_failure_is_reported_in_words(string why, Exception failure, string mentions, string? doesNotMention)
    {
        using var dir = new TempDir();
        var failing = new DriverSaver(new FakeDownloader(failure), new FakeSignatures(valid: true), new ListLog());

        var saved = Assert.Single(await failing.SaveAsync([Offer("sp158000.exe")], dir.Path, null, null, CancellationToken.None));

        Assert.False(saved.Succeeded, why);
        Assert.Contains(mentions, saved.Error, StringComparison.OrdinalIgnoreCase);
        if (doesNotMention is not null)
        {
            Assert.DoesNotContain(doesNotMention, saved.Error, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Empty(Directory.GetFileSystemEntries(dir.Path));
    }

    [Fact]
    public async Task A_signature_check_that_breaks_leaves_no_unchecked_file()
    {
        using var dir = new TempDir();
        var saver = new DriverSaver(new FakeDownloader(), new FakeSignatures(valid: true, throws: new CryptographicException("Bad data.")), new ListLog());

        var saved = await saver.SaveAsync([Offer("sp158000.exe"), Offer("readme.txt")], dir.Path, null, null, CancellationToken.None);

        Assert.False(saved[0].Succeeded);
        Assert.True(saved[1].Succeeded);
        Assert.Equal(["readme.txt"], Directory.GetFileSystemEntries(dir.Path).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Progress_arrives_in_order_before_the_result_and_never_past_whole()
    {
        using var dir = new TempDir();
        var seen = new List<string>();
        var downloader = new FakeDownloader(report: p =>
        {
            p?.Report(new DownloadProgress(5, 10));
            p?.Report(new DownloadProgress(12, 10));
        });
        var saver = new DriverSaver(downloader, new FakeSignatures(valid: true), new ListLog());
        var progress = new SyncProgress<(DriverOffer Offer, double? Fraction)>(p => seen.Add(p.Fraction?.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) ?? "?"));
        var completed = new SyncProgress<SavedDriver>(_ => seen.Add("done"));

        // Called from a busy UI thread: progress must not wait for that thread to be free.
        var previous = SynchronizationContext.Current;
        Task<IReadOnlyList<SavedDriver>> save;
        SynchronizationContext.SetSynchronizationContext(new BusyContext());
        try
        {
            save = saver.SaveAsync([Offer("sp158000.exe")], dir.Path, progress, completed, CancellationToken.None);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await save;
        Assert.Equal(["0.0", "0.5", "1.0", "1.0", "done"], seen);
    }
}
