using System.Text.Json;
using DriverUltimator.Cli;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Platform;
using DriverUltimator.Core.Search;
using DriverUltimator.Tests.Sources.Windows;
using static DriverUltimator.Tests.Cli.CliHarness;

namespace DriverUltimator.Tests.Cli;

public class CliFindAndDownloadTests
{
    private static readonly ModelMatch EliteBook840 = new("hp", "HP", "HP EliteBook 840 G5 Notebook PC", "83B2");
    private static readonly ModelMatch EliteBook850 = new("hp", "HP", "HP EliteBook 850 G5 Notebook PC", "83B2");
    private static readonly ModelMatch ZBook = new("hp", "HP", "HP ZBook 15u G5 Mobile Workstation", "83B3");

    private static DriverFinder Finder(FakeCatalog catalog, FakeDriverSearch? search = null) =>
        new([catalog], search ?? new FakeDriverSearch(), new ListLog());

    private static FakeCatalog Catalog() => new(EliteBook840, EliteBook850, ZBook)
    {
        Drivers =
        [
            Offer("Intel WLAN Driver", "23.110.0.5"),
            Offer("Conexant Audio Driver", "9.0.234.10"),
            Offer("System BIOS", "01.31.00", firmware: true),
            Offer("HP Support Assistant", "9.1", download: false),
        ],
    };

    [Fact]
    public async Task Help_says_there_is_no_install_command_and_exits_with_0()
    {
        var run = await RunAsync(null, "--help");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("There is no install command in this version", run.Out, StringComparison.Ordinal);
        Assert.Contains("dutool scan [--json]", run.Out, StringComparison.Ordinal);
        Assert.Contains("2  scan found something to install", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Version_prints_the_assembly_version_without_a_commit_suffix()
    {
        var run = await RunAsync(null, "--version");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal($"dutool {CliApp.ToolVersion}", run.Out.Trim());
        Assert.Matches(@"^\d+\.\d+\.\d+", CliApp.ToolVersion);
        Assert.DoesNotContain("+", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bad_command_line_exits_with_1_and_points_at_help()
    {
        var run = await RunAsync(null, "install");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("no install command", run.Err, StringComparison.Ordinal);
        Assert.Contains("dutool --help", run.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Find_lists_models_and_drivers_as_json()
    {
        var finder = Finder(Catalog(), new FakeDriverSearch(Offer("Intel - Net - 23.110.0.5", "23.110.0.5")));

        var run = await RunAsync(Services(finder: finder), "find", "EliteBook", "840", "--json");

        Assert.Equal(0, run.ExitCode);
        using var doc = JsonDocument.Parse(run.Out);
        var root = doc.RootElement;
        Assert.Equal(["schemaVersion", "toolVersion", "query", "models", "drivers", "sources"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal("EliteBook 840", root.GetProperty("query").GetString());
        var model = Assert.Single(root.GetProperty("models").EnumerateArray().ToList());
        Assert.Equal(["catalog", "vendor", "name", "key", "aliases"], model.EnumerateObject().Select(p => p.Name));
        Assert.Equal("83B2", model.GetProperty("key").GetString());
        Assert.Equal("23.110.0.5", root.GetProperty("drivers")[0].GetProperty("version").GetString());
        Assert.Equal(2, root.GetProperty("sources").GetArrayLength());
    }

    [Fact]
    public async Task Find_in_text_shows_the_model_key_to_download_with()
    {
        var run = await RunAsync(Services(finder: Finder(Catalog())), "find", "EliteBook 840");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("HP EliteBook 840 G5 Notebook PC", run.Out, StringComparison.Ordinal);
        Assert.Contains("83B2", run.Out, StringComparison.Ordinal);
        Assert.Contains("dutool download <key>", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Find_without_a_finder_explains_it_is_windows_only()
    {
        var run = await RunAsync(Services(finder: null), "find", "EliteBook");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("Windows only", run.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Find_rejects_a_too_short_query()
    {
        var run = await RunAsync(Services(finder: Finder(Catalog())), "find", "hp");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("at least 3 characters", run.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Download_of_a_model_saves_its_drivers_but_not_firmware_or_link_only_packages()
    {
        using var dir = new TempDir();
        var downloader = new WritingDownloader();
        var services = Services(finder: Finder(Catalog()), downloader: downloader);

        var run = await RunAsync(services, "download", "EliteBook 840", "--to", dir.Path);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(["IntelWLANDriver.exe", "ConexantAudioDriver.exe"], downloader.Saved);
        Assert.True(File.Exists(Path.Combine(dir.Path, "IntelWLANDriver.exe")));
        Assert.Contains("Windows 11, version 24H2", run.Out, StringComparison.Ordinal);
        Assert.Contains("this PC", run.Out, StringComparison.Ordinal);
        Assert.Contains("--include-firmware", run.Out, StringComparison.Ordinal);
        Assert.Contains("Skipping HP Support Assistant", run.Out, StringComparison.Ordinal);
        Assert.Contains("signed by HP Inc.", run.Out, StringComparison.Ordinal);
        Assert.Contains("Saved 2 of 2", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Download_with_include_firmware_saves_the_bios_too()
    {
        using var dir = new TempDir();
        var downloader = new WritingDownloader();

        var run = await RunAsync(Services(finder: Finder(Catalog()), downloader: downloader), "download", "83B2", "--to", dir.Path, "--include-firmware");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("SystemBIOS.exe", downloader.Saved);
    }

    [Fact]
    public async Task Models_sharing_one_key_count_as_one_but_different_keys_are_refused()
    {
        using var dir = new TempDir();

        var sameKey = await RunAsync(Services(finder: Finder(Catalog())), "download", "G5", "Notebook", "--to", dir.Path);
        var twoKeys = await RunAsync(Services(finder: Finder(Catalog())), "download", "HP G5", "--to", dir.Path);

        Assert.Equal(0, sameKey.ExitCode);
        Assert.Equal(1, twoKeys.ExitCode);
        Assert.Contains("matches 2 models", twoKeys.Err, StringComparison.Ordinal);
        Assert.Contains("83B3", twoKeys.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("Saving", twoKeys.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Download_of_a_device_saves_only_the_newest_match()
    {
        using var dir = new TempDir();
        var downloader = new WritingDownloader();
        var search = new FakeDriverSearch(Offer("Intel Net 23.110", "23.110.0.5"), Offer("Intel Net 23.100", "23.100.0.4"));

        var run = await RunAsync(Services(finder: Finder(new FakeCatalog(), search), downloader: downloader), "download", @"PCI\VEN_8086&DEV_24FD", "--to", dir.Path);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(["IntelNet23110.exe"], downloader.Saved);
    }

    [Fact]
    public async Task Each_package_is_counted_once_even_when_the_downloader_reports_its_own_start()
    {
        using var dir = new TempDir();

        var run = await RunAsync(Services(finder: Finder(Catalog()), downloader: new StartReportingDownloader()), "download", "83B2", "--to", dir.Path);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("Downloading 1/2: Intel WLAN Driver", run.Err, StringComparison.Ordinal);
        Assert.Contains("Downloading 2/2: Conexant Audio Driver", run.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("3/2", run.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_download_exits_with_1()
    {
        using var dir = new TempDir();
        var services = Services(finder: Finder(Catalog()), downloader: new FailingDownloader());

        var run = await RunAsync(services, "download", "83B2", "--to", dir.Path);

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("failed", run.Out, StringComparison.Ordinal);
        Assert.Contains("Saved 0 of 2", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Download_with_no_match_exits_with_1()
    {
        using var dir = new TempDir();

        var run = await RunAsync(Services(finder: Finder(Catalog())), "download", "Latitude 7420", "--to", dir.Path);

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("nothing matches", run.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_demo_finds_the_elitebook()
    {
        var run = await RunAsync(PlatformFactory.Create(NullAppLog.Instance, demo: true), TestContext.Current.CancellationToken, "find", "EliteBook 840 G5", "--demo", "--json");

        Assert.Equal(0, run.ExitCode);
        using var doc = JsonDocument.Parse(run.Out);
        Assert.Equal("83B2", doc.RootElement.GetProperty("models")[0].GetProperty("key").GetString());
    }

    /// <summary>Reports zero bytes of a known size first, as the real downloader does.</summary>
    private sealed class StartReportingDownloader : Core.Abstractions.IDownloader
    {
        public Task<string> DownloadAsync(Core.Models.DownloadSpec spec, string destinationDirectory, IProgress<Core.Models.DownloadProgress>? progress, CancellationToken ct)
        {
            progress?.Report(new Core.Models.DownloadProgress(0, 100));
            var path = Path.Combine(destinationDirectory, spec.FileName);
            File.WriteAllText(path, "package");
            progress?.Report(new Core.Models.DownloadProgress(100, 100));
            return Task.FromResult(path);
        }
    }

    private sealed class FailingDownloader : Core.Abstractions.IDownloader
    {
        public Task<string> DownloadAsync(Core.Models.DownloadSpec spec, string destinationDirectory, IProgress<Core.Models.DownloadProgress>? progress, CancellationToken ct) =>
            throw new InvalidDataException("SHA-256 mismatch.");
    }
}
