using System.Security.Cryptography;
using System.Text;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Sources.Windows;

namespace DriverUltimator.Tests.Sources.Windows;

public class CatalogCacheTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Downloads_once_and_reuses_the_copy_for_24_hours()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler().Add("https://example.test/a.xml", "<a/>");
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var cache = new CatalogCache(new HttpClient(handler), dir.Path, clock);

        var first = await cache.GetFileAsync(new Uri("https://example.test/a.xml"), "x/a.xml", TestContext.Current.CancellationToken);
        var second = await cache.GetFileAsync(new Uri("https://example.test/a.xml"), "x/a.xml", TestContext.Current.CancellationToken);

        Assert.Equal(first, second);
        Assert.Single(handler.Requests);
        Assert.Equal("<a/>", await File.ReadAllTextAsync(first, TestContext.Current.CancellationToken));

        clock.Now = clock.Now.AddHours(25);
        await cache.GetFileAsync(new Uri("https://example.test/a.xml"), "x/a.xml", TestContext.Current.CancellationToken);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Rejects_a_download_whose_sha256_does_not_match()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler().Add("https://example.test/a.xml", "<a/>");
        var cache = new CatalogCache(new HttpClient(handler), dir.Path);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            cache.GetFileAsync(new Uri("https://example.test/a.xml"), "a.xml", TestContext.Current.CancellationToken, new string('0', 64)));
        Assert.Contains("SHA-256", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(dir.Path, "a.xml")));
    }

    [Fact]
    public async Task Accepts_a_matching_sha256()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler().Add("https://example.test/a.xml", "<a/>");
        var cache = new CatalogCache(new HttpClient(handler), dir.Path);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("<a/>")));

        var path = await cache.GetFileAsync(new Uri("https://example.test/a.xml"), "a.xml", TestContext.Current.CancellationToken, hash.ToLowerInvariant());
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Http_errors_have_a_readable_message()
    {
        using var dir = new TempDir();
        var cache = new CatalogCache(new HttpClient(new FakeHttpHandler()), dir.Path);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            cache.GetFileAsync(new Uri("https://example.test/missing.cab"), "m.cab", TestContext.Current.CancellationToken));
        Assert.Contains("404", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Cache_keys_cannot_escape_the_cache_folder()
    {
        using var dir = new TempDir();
        var cache = new CatalogCache(new HttpClient(new FakeHttpHandler()), dir.Path);
        Assert.Throws<ArgumentException>(() => cache.PathFor(Path.Combine("..", "evil.txt")));
    }

    [Fact]
    public void Cache_keys_cannot_escape_into_a_folder_that_differs_only_in_case()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux file systems are case-sensitive here.");
        using var dir = new TempDir();
        var root = Path.Combine(dir.Path, "cache");
        var cache = new CatalogCache(new HttpClient(new FakeHttpHandler()), root);

        Assert.Throws<ArgumentException>(() => cache.PathFor(Path.Combine("..", "CACHE", "evil.txt")));
    }

    [Fact]
    public async Task An_empty_cached_file_is_downloaded_again()
    {
        using var dir = new TempDir();
        await File.WriteAllBytesAsync(Path.Combine(dir.Path, "a.xml"), [], TestContext.Current.CancellationToken);
        var handler = new FakeHttpHandler().Add("https://example.test/a.xml", "<a/>");
        var cache = new CatalogCache(new HttpClient(handler), dir.Path);

        var path = await cache.GetFileAsync(new Uri("https://example.test/a.xml"), "a.xml", TestContext.Current.CancellationToken);

        Assert.Single(handler.Requests);
        Assert.Equal("<a/>", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_copy_dated_hours_in_the_future_is_not_trusted()
    {
        using var dir = new TempDir();
        var now = DateTimeOffset.UtcNow;
        var cached = Path.Combine(dir.Path, "a.xml");
        await File.WriteAllTextAsync(cached, "<old/>", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(cached, now.UtcDateTime.AddHours(20));
        var handler = new FakeHttpHandler().Add("https://example.test/a.xml", "<a/>");
        var cache = new CatalogCache(new HttpClient(handler), dir.Path, new FixedClock(now));

        await cache.GetFileAsync(new Uri("https://example.test/a.xml"), "a.xml", TestContext.Current.CancellationToken);

        Assert.Single(handler.Requests);
        Assert.Equal("<a/>", await File.ReadAllTextAsync(cached, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_download_by_another_process_does_not_block_this_one()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler().Add("https://example.test/a.xml", "<a/>");
        var cache = new CatalogCache(new HttpClient(handler), dir.Path);

        // The other copy of the app holds its temporary file open without sharing.
        await using (new FileStream(Path.Combine(dir.Path, "a.xml.partial"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var path = await cache.GetFileAsync(new Uri("https://example.test/a.xml"), "a.xml", TestContext.Current.CancellationToken);
            Assert.Equal("<a/>", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task An_expired_copy_is_revalidated_with_its_etag_instead_of_downloaded_again()
    {
        using var dir = new TempDir();
        var handler = new EtagHandler("\"v1\"", "<a/>");
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var cache = new CatalogCache(new HttpClient(handler), dir.Path, clock);
        var url = new Uri("https://example.test/a.xml");

        var path = await cache.GetFileAsync(url, "a.xml", TestContext.Current.CancellationToken);
        clock.Now = clock.Now.AddHours(25);
        Assert.False(cache.IsFresh(path));
        var again = await cache.GetFileAsync(url, "a.xml", TestContext.Current.CancellationToken);

        Assert.Equal(path, again);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("\"v1\"", Assert.Single(handler.Requests[1].Headers.IfNoneMatch).Tag);
        Assert.Equal(1, handler.FullResponses);
        Assert.Equal("<a/>", await File.ReadAllTextAsync(again, TestContext.Current.CancellationToken));
        Assert.True(cache.IsFresh(again));
    }

    [Fact]
    public async Task A_not_modified_answer_for_a_damaged_copy_falls_back_to_a_full_download()
    {
        using var dir = new TempDir();
        var handler = new EtagHandler("\"v1\"", "<a/>");
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var cache = new CatalogCache(new HttpClient(handler), dir.Path, clock);
        var url = new Uri("https://example.test/a.xml");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("<a/>")));

        var path = await cache.GetFileAsync(url, "a.xml", TestContext.Current.CancellationToken, hash);
        await File.WriteAllTextAsync(path, "<damaged", TestContext.Current.CancellationToken);
        clock.Now = clock.Now.AddHours(25);
        await cache.GetFileAsync(url, "a.xml", TestContext.Current.CancellationToken, hash);

        Assert.Equal(2, handler.FullResponses);
        Assert.Equal("<a/>", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Per_file_locks_are_dropped_once_nobody_needs_them()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler();
        for (var i = 0; i < 50; i++)
        {
            handler.Add($"https://example.test/m{i}.xml", "<m/>");
        }

        var cache = new CatalogCache(new HttpClient(handler), dir.Path);
        var keys = Enumerable.Range(0, 50).Select(i => $"lenovo/m{i}.xml").ToList();

        await Task.WhenAll(keys.Select((k, i) => cache.GetFileAsync(new Uri($"https://example.test/m{i}.xml"), k, TestContext.Current.CancellationToken)));
        await Task.WhenAll(keys.Select((k, i) => cache.GetFileAsync(new Uri($"https://example.test/m{i}.xml"), k, TestContext.Current.CancellationToken)));

        Assert.Equal(50, handler.Requests.Count);
        Assert.Equal(0, CatalogCache.LocksHeldUnder(dir.Path));
    }

    [Fact]
    public async Task Invalidate_makes_the_next_request_download_again()
    {
        using var dir = new TempDir();
        var handler = new FakeHttpHandler().Add("https://example.test/a.xml", "<a/>");
        var cache = new CatalogCache(new HttpClient(handler), dir.Path);
        var url = new Uri("https://example.test/a.xml");

        await cache.GetFileAsync(url, "a.xml", TestContext.Current.CancellationToken);
        await cache.InvalidateAsync("a.xml", TestContext.Current.CancellationToken);
        await cache.GetFileAsync(url, "a.xml", TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Pruning_deletes_unused_catalogs_and_stale_temporary_files_but_nothing_else()
    {
        using var dir = new TempDir();
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var handler = new FakeHttpHandler().Add("https://example.test/old.xml", "<old/>").Add("https://example.test/new.xml", "<new/>");
        var cache = new CatalogCache(new HttpClient(handler), dir.Path, clock);
        var old = await cache.GetFileAsync(new Uri("https://example.test/old.xml"), "lenovo/old.xml", TestContext.Current.CancellationToken);
        var recent = await cache.GetFileAsync(new Uri("https://example.test/new.xml"), "lenovo/new.xml", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(old, clock.Now.UtcDateTime.AddDays(-40));
        var extracted = Path.Combine(dir.Path, "hp", "extracted", "platformList", "platformList.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(extracted)!);
        await File.WriteAllTextAsync(extracted, "<x/>", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(extracted, clock.Now.UtcDateTime.AddYears(-3));
        var partial = Path.Combine(dir.Path, "lenovo", "gone.xml.0123.partial");
        await File.WriteAllTextAsync(partial, "<g", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(partial, clock.Now.UtcDateTime.AddHours(-3));

        var deleted = cache.Prune();

        Assert.Equal(2, deleted);
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(old + CatalogCache.MetaSuffix));
        Assert.False(File.Exists(partial));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(extracted));
    }

    [Fact]
    public async Task Pruning_keeps_the_total_under_the_cap_by_deleting_expired_catalogs_first()
    {
        using var dir = new TempDir();
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var handler = new FakeHttpHandler();
        for (var i = 0; i < 4; i++)
        {
            handler.Add($"https://example.test/{i}.xml", new byte[1000]);
        }

        var cache = new CatalogCache(new HttpClient(handler), dir.Path, clock);
        var paths = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            paths.Add(await cache.GetFileAsync(new Uri($"https://example.test/{i}.xml"), $"{i}.xml", TestContext.Current.CancellationToken));
            File.SetLastWriteTimeUtc(paths[i], clock.Now.UtcDateTime.AddDays(-4 + i));
        }

        // 0, 1 and 2 have expired, 3 is fresh; only 2500 bytes may stay.
        File.SetLastWriteTimeUtc(paths[3], clock.Now.UtcDateTime.AddHours(-1));
        cache.Prune(TimeSpan.FromDays(30), maxTotalBytes: 2500);

        Assert.Equal([false, false, true, true], paths.Select(File.Exists));
    }

    /// <summary>Answers with an ETag, and 304 when the request names it.</summary>
    private sealed class EtagHandler(string etag, string body) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        public int FullResponses { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (request.Headers.IfNoneMatch.Any(t => t.Tag == etag))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotModified));
            }

            FullResponses++;
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) };
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(etag);
            return Task.FromResult(response);
        }
    }
}

public class TryUriTests
{
    [Theory]
    [InlineData("https://downloads.dell.com/a.exe", true)]
    [InlineData(" http://www.hp.com/notes.html ", true)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData(@"\\server\share\setup.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ms-settings:windowsupdate", false)]
    [InlineData("/downloads/a.exe", false)]
    [InlineData("", false)]
    public void Only_web_addresses_are_accepted(string text, bool accepted) =>
        Assert.Equal(accepted, WindowsCatalogHelpers.TryUri(text) is not null);

    [Theory]
    [InlineData("http://downloads.dell.com/FOLDER1/a.exe", "https://downloads.dell.com/FOLDER1/a.exe")]
    [InlineData("http://ftp.hp.com/pub/softpaq/sp1.exe", "https://ftp.hp.com/pub/softpaq/sp1.exe")]
    [InlineData("HTTP://Download.Lenovo.com/pccbbs/x.exe?a=1", "https://download.lenovo.com/pccbbs/x.exe?a=1")]
    [InlineData("http://us.download.nvidia.com/Windows/1.exe", "https://us.download.nvidia.com/Windows/1.exe")]
    [InlineData("http://catalog.s.download.windowsupdate.com/d/a.cab", "https://catalog.s.download.windowsupdate.com/d/a.cab")]
    [InlineData("http://download.windowsupdate.com/d/a.cab", "http://download.windowsupdate.com/d/a.cab")]
    [InlineData("http://www.hqdvdrup02.nvidia.com/gfe", "http://www.hqdvdrup02.nvidia.com/gfe")]
    [InlineData("http://downloads.dell.com:8080/a.exe", "http://downloads.dell.com:8080/a.exe")]
    public void Plain_http_links_to_vendor_download_hosts_become_https(string text, string expected) =>
        Assert.Equal(expected, WindowsCatalogHelpers.TryUri(text)!.AbsoluteUri);
}

public class CabExtractorTests
{
    [Fact]
    public async Task Runs_expand_with_all_files_into_a_separate_folder()
    {
        using var dir = new TempDir();
        var cab = Path.Combine(dir.Path, "platformList.cab");
        await File.WriteAllBytesAsync(cab, [(byte)'M', (byte)'S', (byte)'C', (byte)'F', 0, 0], TestContext.Current.CancellationToken);
        var outDir = Path.Combine(dir.Path, "out");
        var runner = new FakeProcessRunner((_, args) =>
        {
            File.WriteAllText(Path.Combine(args[2], "platformList.cab"), "<ImagePal/>");
            return new ProcessResult(0, string.Empty, string.Empty);
        });

        var extracted = await new CabExtractor(runner).ExtractSingleFileAsync(cab, outDir, TestContext.Current.CancellationToken);

        var call = Assert.Single(runner.Calls);
        Assert.EndsWith(Path.Combine("System32", "expand.exe"), call.File, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([cab, "-F:*", Path.GetFullPath(outDir)], call.Args);
        Assert.Equal(Path.Combine(Path.GetFullPath(outDir), "platformList.cab"), extracted);
    }

    [Fact]
    public async Task Refuses_to_extract_into_the_cabs_own_folder()
    {
        using var dir = new TempDir();
        var cab = Path.Combine(dir.Path, "a.cab");
        await File.WriteAllBytesAsync(cab, "MSCF"u8.ToArray(), TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            new CabExtractor(new FakeProcessRunner()).ExtractSingleFileAsync(cab, dir.Path + Path.DirectorySeparatorChar, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Plain_xml_is_returned_without_running_expand()
    {
        using var dir = new TempDir();
        var xml = Path.Combine(dir.Path, "catalog.cab");
        await File.WriteAllTextAsync(xml, "<?xml version=\"1.0\"?><a/>", TestContext.Current.CancellationToken);
        var runner = new FakeProcessRunner();

        var result = await new CabExtractor(runner).ExtractSingleFileAsync(xml, Path.Combine(dir.Path, "out"), TestContext.Current.CancellationToken);

        Assert.Equal(xml, result);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Expand_failure_is_reported_in_plain_words()
    {
        using var dir = new TempDir();
        var cab = Path.Combine(dir.Path, "a.cab");
        await File.WriteAllBytesAsync(cab, "MSCF"u8.ToArray(), TestContext.Current.CancellationToken);
        var runner = new FakeProcessRunner((_, _) => new ProcessResult(1, string.Empty, "Can't open input file"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new CabExtractor(runner).ExtractSingleFileAsync(cab, Path.Combine(dir.Path, "out"), TestContext.Current.CancellationToken));
        Assert.Contains("Could not unpack a.cab", ex.Message, StringComparison.Ordinal);
    }
}

public class HardwareIdMatcherTests
{
    private static ParsedDevice Dev(params string[] ids) => new(TestSystems.Device("d", ids));

    [Fact]
    public void Same_chip_with_another_boards_subsys_still_matches()
    {
        var m = HardwareIdMatcher.Match(@"PCI\VEN_8086&DEV_5917&SUBSYS_824B103C", Dev(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C&REV_07"));
        Assert.Equal(MatchStrength.SameChip, m);
    }

    [Fact]
    public void Equal_subsys_is_the_strongest_match()
    {
        var m = HardwareIdMatcher.Match(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C", Dev(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C&REV_07"));
        Assert.Equal(MatchStrength.ExactSubsystem, m);
    }

    [Fact]
    public void Different_bus_with_the_same_ids_does_not_match()
    {
        var m = HardwareIdMatcher.Match(@"INTELAUDIO\FUNC_01&VEN_14F1&DEV_2008&SUBSYS_103C8377", Dev(@"HDAUDIO\FUNC_01&VEN_14F1&DEV_2008&SUBSYS_103C83B2&REV_1001"));
        Assert.Equal(MatchStrength.None, m);
    }

    [Fact]
    public void Usb_interface_ids_must_name_the_same_interface()
    {
        const string cameraInterface = @"USB\VID_04F2&PID_B67C&MI_00";
        Assert.Equal(MatchStrength.SameChip, HardwareIdMatcher.Match(cameraInterface, Dev(@"USB\VID_04F2&PID_B67C&REV_0010&MI_00")));
        Assert.Equal(MatchStrength.None, HardwareIdMatcher.Match(cameraInterface, Dev(@"USB\VID_04F2&PID_B67C&REV_0010", @"USB\VID_04F2&PID_B67C")));
        Assert.Equal(MatchStrength.None, HardwareIdMatcher.Match(cameraInterface, Dev(@"USB\VID_04F2&PID_B67C&REV_0010&MI_02")));
    }

    [Theory]
    [InlineData(@"ACPI\HPQ6001", @"ACPI\HPQ6001", true)]
    [InlineData(@"acpi\hpq6001", @"ACPI\HPQ6001", true)]
    [InlineData(@"HID\SYNA3062&Col01", @"HID\SYNA3062&COL01", true)]
    [InlineData(@"HID\SYNA3062", @"HID\SYNA3062&COL01", true)]
    [InlineData(@"ACPI\INT34", @"ACPI\INT3446", false)]
    [InlineData(@"ACPI\HPQ6001", @"ACPI\HPQ6002", false)]
    public void Other_ids_match_by_prefix_on_a_boundary(string catalogId, string deviceId, bool expected) =>
        Assert.Equal(expected, HardwareIdMatcher.Match(catalogId, Dev(deviceId)) == MatchStrength.Prefix);
}
