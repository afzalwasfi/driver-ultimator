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
