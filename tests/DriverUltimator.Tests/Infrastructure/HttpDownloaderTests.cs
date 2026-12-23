using System.Net;
using System.Security.Cryptography;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Tests.Infrastructure;

public sealed class HttpDownloaderTests : IDisposable
{
    private static readonly byte[] Payload = [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i * 31))];
    private static readonly Uri Url = new("https://downloads.example.com/sp99999.exe");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "du-dl-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static DownloadSpec Spec(string? sha256 = null, string? sha1 = null, string? md5 = null, string fileName = "sp99999.exe") =>
        new() { Url = Url, FileName = fileName, Sha256 = sha256, Sha1 = sha1, Md5 = md5 };

    private static HttpDownloader Downloader(FakeHandler handler, TimeSpan? stall = null) =>
        new(new HttpClient(handler), NullAppLog.Instance, stall ?? TimeSpan.FromSeconds(30), _ => TimeSpan.Zero);

    [Fact]
    public async Task Downloads_verifies_sha256_and_reports_progress()
    {
        var handler = new FakeHandler(_ => FakeHandler.Ok(Payload));
        var reports = new List<DownloadProgress>();
        var progress = new SyncProgress<DownloadProgress>(reports.Add);

        var path = await Downloader(handler).DownloadAsync(Spec(sha256: Sha256(Payload).ToLowerInvariant()), _dir, progress, TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(_dir, "sp99999.exe"), path);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(path + ".part"));
        Assert.Equal(new DownloadProgress(Payload.Length, Payload.Length), reports[^1]);
        Assert.Equal(1.0, reports[^1].Fraction);
    }

    [Fact]
    public async Task Hash_mismatch_deletes_the_file_and_throws_InvalidDataException()
    {
        var handler = new FakeHandler(_ => FakeHandler.Ok(Payload));
        var wrong = new string('A', 64);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Downloader(handler).DownloadAsync(Spec(sha256: wrong), _dir, null, TestContext.Current.CancellationToken));

        Assert.Contains("SHA-256", ex.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_dir));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Sha256_wins_over_sha1_and_md5()
    {
        var handler = new FakeHandler(_ => FakeHandler.Ok(Payload));

        // Correct SHA-256 with deliberately wrong weaker hashes: only SHA-256 must be checked.
        var path = await Downloader(handler).DownloadAsync(Spec(sha256: Sha256(Payload), sha1: new string('0', 40), md5: new string('0', 32)), _dir, null, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Sha1_is_used_when_no_sha256_and_wins_over_md5()
    {
        var handler = new FakeHandler(_ => FakeHandler.Ok(Payload));
        var sha1 = Convert.ToHexString(SHA1.HashData(Payload));

        var path = await Downloader(handler).DownloadAsync(Spec(sha1: sha1, md5: new string('0', 32)), _dir, null, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(path));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Downloader(handler).DownloadAsync(Spec(sha1: new string('0', 40), md5: Convert.ToHexString(MD5.HashData(Payload))), _dir, null, TestContext.Current.CancellationToken));
        Assert.Contains("SHA-1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Md5_is_checked_when_it_is_the_only_hash()
    {
        var handler = new FakeHandler(_ => FakeHandler.Ok(Payload));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Downloader(handler).DownloadAsync(Spec(md5: new string('0', 32)), _dir, null, TestContext.Current.CancellationToken));

        Assert.Contains("MD5", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("..\\evil.exe")]
    [InlineData("sub/evil.exe")]
    [InlineData("sub\\evil.exe")]
    [InlineData("C:evil.exe")]
    [InlineData("a..b.exe")]
    [InlineData("..")]
    [InlineData("")]
    public async Task File_names_with_separators_or_dot_dot_are_rejected(string fileName)
    {
        var handler = new FakeHandler(_ => FakeHandler.Ok(Payload));

        await Assert.ThrowsAsync<ArgumentException>(() => Downloader(handler).DownloadAsync(Spec(fileName: fileName), _dir, null, TestContext.Current.CancellationToken));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Existing_file_with_matching_hash_is_not_downloaded_again()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllBytesAsync(Path.Combine(_dir, "sp99999.exe"), Payload, TestContext.Current.CancellationToken);
        var handler = new FakeHandler(_ => FakeHandler.Ok(Payload));

        var path = await Downloader(handler).DownloadAsync(Spec(sha256: Sha256(Payload)), _dir, null, TestContext.Current.CancellationToken);

        Assert.Equal(0, handler.Calls);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Existing_file_with_wrong_hash_is_replaced()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllBytesAsync(Path.Combine(_dir, "sp99999.exe"), [1, 2, 3], TestContext.Current.CancellationToken);
        var handler = new FakeHandler(_ => FakeHandler.Ok(Payload));

        var path = await Downloader(handler).DownloadAsync(Spec(sha256: Sha256(Payload)), _dir, null, TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.Calls);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Server_errors_are_retried_then_succeed()
    {
        var handler = new FakeHandler(call => call < 3
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : FakeHandler.Ok(Payload));

        var path = await Downloader(handler).DownloadAsync(Spec(sha256: Sha256(Payload)), _dir, null, TestContext.Current.CancellationToken);

        Assert.Equal(3, handler.Calls);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Gives_up_after_three_retries_with_a_clear_message()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));

        var ex = await Assert.ThrowsAsync<IOException>(() => Downloader(handler).DownloadAsync(Spec(), _dir, null, TestContext.Current.CancellationToken));

        Assert.Equal(4, handler.Calls);
        Assert.Contains("after 4 attempts", ex.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Not_found_is_not_retried()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Downloader(handler).DownloadAsync(Spec(), _dir, null, TestContext.Current.CancellationToken));

        Assert.Equal(1, handler.Calls);
        Assert.Contains("no longer works", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connection_dropped_mid_stream_is_retried()
    {
        var handler = new FakeHandler(call => call == 1
            ? FakeHandler.WithStream(new FailingStream(Payload, failAfter: 50_000), Payload.Length)
            : FakeHandler.Ok(Payload));

        var path = await Downloader(handler).DownloadAsync(Spec(sha256: Sha256(Payload)), _dir, null, TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Calls);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Stalled_download_is_detected_and_retried()
    {
        var handler = new FakeHandler(call => call == 1
            ? FakeHandler.WithStream(new StallingStream(), null)
            : FakeHandler.Ok(Payload));

        var path = await Downloader(handler, stall: TimeSpan.FromMilliseconds(200)).DownloadAsync(Spec(sha256: Sha256(Payload)), _dir, null, TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Calls);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Short_body_is_treated_as_a_dropped_connection()
    {
        var handler = new FakeHandler(call => call == 1
            ? FakeHandler.WithStream(new MemoryStream(Payload[..1000]), Payload.Length)
            : FakeHandler.Ok(Payload));

        await Downloader(handler).DownloadAsync(Spec(), _dir, null, TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Cancellation_is_not_retried()
    {
        using var cts = new CancellationTokenSource();
        var handler = new FakeHandler(_ =>
        {
            cts.Cancel();
            return FakeHandler.WithStream(new StallingStream(), null);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Downloader(handler).DownloadAsync(Spec(), _dir, null, cts.Token));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Plain_http_links_are_fetched_over_https()
    {
        var handler = new FakeHandler(_ => FakeHandler.Ok(Payload));
        var spec = Spec() with { Url = new Uri("http://ftp.hp.com:80/pub/softpaq/sp99999.exe") };

        await Downloader(handler).DownloadAsync(spec, _dir, null, TestContext.Current.CancellationToken);

        Assert.Equal(new Uri("https://ftp.hp.com/pub/softpaq/sp99999.exe"), handler.LastUrl);
    }

    [Fact]
    public async Task Https_links_are_used_unchanged()
    {
        var handler = new FakeHandler(_ => FakeHandler.Ok(Payload));
        var spec = Spec() with { Url = new Uri("https://downloads.example.com:8443/a/sp99999.exe?x=1") };

        await Downloader(handler).DownloadAsync(spec, _dir, null, TestContext.Current.CancellationToken);

        Assert.Equal(spec.Url, handler.LastUrl);
    }

    [Fact]
    public async Task Announced_length_far_beyond_the_catalog_size_is_refused_before_writing()
    {
        var handler = new FakeHandler(_ => FakeHandler.WithStream(new EndlessStream(), 50L * 1024 * 1024 * 1024));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Downloader(handler).DownloadAsync(Spec() with { SizeBytes = Payload.Length }, _dir, null, TestContext.Current.CancellationToken));

        Assert.Contains("more data", ex.Message, StringComparison.Ordinal);
        Assert.Equal(1, handler.Calls);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Body_without_a_length_is_cut_off_once_it_passes_the_limit()
    {
        var stream = new EndlessStream();
        var handler = new FakeHandler(_ => FakeHandler.WithStream(stream, null));

        await Assert.ThrowsAsync<InvalidDataException>(() => Downloader(handler).DownloadAsync(Spec() with { SizeBytes = Payload.Length }, _dir, null, TestContext.Current.CancellationToken));

        Assert.Equal(1, handler.Calls);
        Assert.InRange(stream.Delivered, HttpDownloader.MaxBytes(Payload.Length), HttpDownloader.MaxBytes(Payload.Length) + 1024 * 1024);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Size_limit_leaves_room_over_the_catalog_size_and_caps_unknown_sizes()
    {
        Assert.Equal(1000 + (64L * 1024 * 1024), HttpDownloader.MaxBytes(1000));
        Assert.Equal(3L * 1024 * 1024 * 1024, HttpDownloader.MaxBytes(1536L * 1024 * 1024));
        Assert.Equal(8L * 1024 * 1024 * 1024, HttpDownloader.MaxBytes(null));
        Assert.Equal(8L * 1024 * 1024 * 1024, HttpDownloader.MaxBytes(0));
    }

    [Fact]
    public async Task Body_matching_the_catalog_size_without_a_length_header_downloads()
    {
        var handler = new FakeHandler(_ => FakeHandler.WithStream(new MemoryStream(Payload), null));

        var path = await Downloader(handler).DownloadAsync(Spec(sha256: Sha256(Payload)) with { SizeBytes = Payload.Length }, _dir, null, TestContext.Current.CancellationToken);

        Assert.Equal(Payload, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Cancelling_mid_download_leaves_no_partial_file()
    {
        using var cts = new CancellationTokenSource();
        var handler = new FakeHandler(_ => FakeHandler.WithStream(new CancellingStream(Payload, cancelAfter: 50_000, cts), Payload.Length));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Downloader(handler).DownloadAsync(Spec(sha256: Sha256(Payload)), _dir, null, cts.Token));

        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Cancelling_while_waiting_to_retry_leaves_no_partial_file()
    {
        using var cts = new CancellationTokenSource();
        var handler = new FakeHandler(_ => FakeHandler.WithStream(new FailingStream(Payload, failAfter: 50_000), Payload.Length));
        var downloader = new HttpDownloader(new HttpClient(handler), NullAppLog.Instance, TimeSpan.FromSeconds(30), _ =>
        {
            cts.Cancel();
            return TimeSpan.FromSeconds(30);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => downloader.DownloadAsync(Spec(sha256: Sha256(Payload)), _dir, null, cts.Token));

        Assert.Equal(1, handler.Calls);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    /// <summary>Reports synchronously, unlike <see cref="Progress{T}"/>, so tests can assert on the last value.</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class FakeHandler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private int _calls;

        public int Calls => _calls;

        public Uri? LastUrl { get; private set; }

        public static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

        public static HttpResponseMessage WithStream(Stream body, long? length)
        {
            var content = new StreamContent(body);
            content.Headers.ContentLength = length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref _calls);
            LastUrl = request.RequestUri;
            return Task.FromResult(respond(call));
        }
    }

    private sealed class FailingStream(byte[] data, int failAfter) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position >= failAfter)
            {
                throw new IOException("The connection was reset.");
            }

            return await base.ReadAsync(buffer[..Math.Min(buffer.Length, failAfter - (int)Position)], cancellationToken);
        }
    }

    /// <summary>Never ends: every read fills the buffer with zeros, as a misbehaving server streaming forever would.</summary>
    private sealed class EndlessStream : Stream
    {
        public long Delivered { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => Delivered; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Clear(buffer, offset, count);
            Delivered += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            buffer.Span.Clear();
            Delivered += buffer.Length;
            return ValueTask.FromResult(buffer.Length);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Delivers <paramref name="cancelAfter"/> bytes, then cancels the caller's token and waits for it.</summary>
    private sealed class CancellingStream(byte[] data, int cancelAfter, CancellationTokenSource cts) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position >= cancelAfter)
            {
                await cts.CancelAsync();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return await base.ReadAsync(buffer[..Math.Min(buffer.Length, cancelAfter - (int)Position)], cancellationToken);
        }
    }

    private sealed class StallingStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}
