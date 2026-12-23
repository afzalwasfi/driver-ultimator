using System.Text.Json;
using DriverUltimator.Cli;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform;
using static DriverUltimator.Tests.Cli.CliHarness;

namespace DriverUltimator.Tests.Cli;

public class CliScanTests
{
    private static readonly DeviceInfo Wifi = Device("wifi", "Intel Wireless-AC 8265", "20.70.16.4");

    [Fact]
    public async Task An_up_to_date_pc_exits_with_0()
    {
        var run = await RunAsync(Services([Wifi], [new FakeSource()]), "scan");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("Up to date (1)", run.Out, StringComparison.Ordinal);
        Assert.Contains("Intel Wireless-AC 8265", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_newer_driver_exits_with_2_and_shows_both_versions_and_the_source()
    {
        var run = await RunAsync(Services([Wifi], [new FakeSource(Offer("Intel WLAN Driver", "23.110.0.5", "wifi"))]), "scan");

        Assert.Equal(2, run.ExitCode);
        Assert.Contains("Updates available (1)", run.Out, StringComparison.Ordinal);
        var line = run.Out.Split('\n').Single(l => l.Contains("Intel Wireless-AC 8265", StringComparison.Ordinal));
        Assert.Contains("20.70.16.4", line, StringComparison.Ordinal);
        Assert.Contains("23.110.0.5", line, StringComparison.Ordinal);
        Assert.Contains("HP official catalog", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_firmware_update_alone_exits_with_2()
    {
        var run = await RunAsync(Services([Wifi], [new FakeSource(Offer("System BIOS", "01.31.00", firmware: true))]), "scan");

        Assert.Equal(2, run.ExitCode);
        Assert.Contains("Firmware and system updates (1)", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_driver_nobody_offers_is_not_something_to_install()
    {
        var unknown = Device("unknown", "Unknown device", state: DeviceState.MissingDriver);

        var run = await RunAsync(Services([unknown], [new FakeSource()]), "scan");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("no official driver found", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_source_with_nothing_found_exits_with_1_and_warns()
    {
        var run = await RunAsync(Services([Wifi], [new FakeSource(), FakeSource.Failing()]), "scan");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("nvidia could not be checked", run.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Updates_found_still_exit_with_2_when_another_source_failed()
    {
        var run = await RunAsync(Services([Wifi], [new FakeSource(Offer("Intel WLAN Driver", "23.110.0.5", "wifi")), FakeSource.Failing()]), "scan");

        Assert.Equal(2, run.ExitCode);
    }

    [Fact]
    public async Task Json_output_has_the_documented_shape()
    {
        var missing = Device("sensor", "PCI Data Acquisition Controller", state: DeviceState.MissingDriver);
        var services = Services(
            [Wifi, missing, Device("bt", "Intel Bluetooth", "23.60.5.10")],
            [new FakeSource(Offer("Intel WLAN Driver", "23.110.0.5", "wifi"), Offer("Intel DPTF", "8.7.1", "sensor"), Offer("System BIOS", "01.31.00", firmware: true))]);

        var run = await RunAsync(services, "scan", "--json");

        Assert.Equal(2, run.ExitCode);
        using var doc = JsonDocument.Parse(run.Out);
        var root = doc.RootElement;
        Assert.Equal(
            ["schemaVersion", "toolVersion", "completedAt", "system", "summary", "missing", "updates", "firmware", "upToDate", "sources"],
            root.EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("windows", root.GetProperty("system").GetProperty("os").GetString());

        var summary = root.GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("missing").GetInt32());
        Assert.Equal(1, summary.GetProperty("updates").GetInt32());
        Assert.Equal(1, summary.GetProperty("firmware").GetInt32());
        Assert.Equal(1, summary.GetProperty("upToDate").GetInt32());
        Assert.True(summary.GetProperty("updatesAvailable").GetBoolean());

        var update = Assert.Single(root.GetProperty("updates").EnumerateArray().ToList());
        Assert.Equal(
            ["device", "instanceId", "deviceClass", "status", "installedVersion", "installedDate", "installedProvider", "offer"],
            update.EnumerateObject().Select(p => p.Name));
        Assert.Equal("update-available", update.GetProperty("status").GetString());
        Assert.Equal("20.70.16.4", update.GetProperty("installedVersion").GetString());
        var offer = update.GetProperty("offer");
        Assert.Equal(
            ["title", "version", "releaseDate", "category", "source", "sourceName", "isFirmware", "mayRequireReboot", "downloadUrl", "fileName", "sizeBytes", "detailsUrl", "description"],
            offer.EnumerateObject().Select(p => p.Name));
        Assert.Equal("23.110.0.5", offer.GetProperty("version").GetString());
        Assert.Equal("hp", offer.GetProperty("source").GetString());
        Assert.Equal("2026-10-07", offer.GetProperty("releaseDate").GetString());
        Assert.Equal(JsonValueKind.Null, offer.GetProperty("sizeBytes").ValueKind);

        Assert.Equal("missing-with-fix", root.GetProperty("missing")[0].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("missing")[0].GetProperty("installedVersion").ValueKind);
        Assert.True(root.GetProperty("firmware")[0].GetProperty("isFirmware").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("upToDate")[0].GetProperty("offer").ValueKind);
        Assert.Equal(
            ["id", "name", "succeeded", "count", "error", "seconds"],
            root.GetProperty("sources")[0].EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task Json_output_goes_to_stdout_alone_and_progress_to_stderr()
    {
        var run = await RunAsync(Services([Wifi], [new FakeSource()]), "scan", "--json");

        using var _ = JsonDocument.Parse(run.Out);
        Assert.Contains("Listing devices", run.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_a_scan_exits_with_1_and_says_so()
    {
        var started = new TaskCompletionSource();
        using var cts = new CancellationTokenSource();
        var running = RunAsync(Services([Wifi], [FakeSource.Blocking(started)]), cts.Token, "scan");

        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        var run = await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("Cancelled.", run.Err, StringComparison.Ordinal);
        Assert.Equal(string.Empty, run.Out);
    }

    [Fact]
    public async Task A_platform_that_fails_exits_with_1_and_prints_why()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var code = await CliApp.RunAsync(["scan"], _ => throw new PlatformNotSupportedException("Driver Ultimator runs on Windows and Linux."), stdout, stderr, TestContext.Current.CancellationToken);

        Assert.Equal(1, code);
        Assert.Contains("runs on Windows and Linux", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_demo_scan_finds_updates_and_its_json_parses()
    {
        var run = await RunAsync(PlatformFactory.Create(NullAppLog.Instance, demo: true), TestContext.Current.CancellationToken, "scan", "--json", "--demo");

        Assert.Equal(2, run.ExitCode);
        using var doc = JsonDocument.Parse(run.Out);
        Assert.Equal("HP EliteBook 840 G5", doc.RootElement.GetProperty("system").GetProperty("model").GetString());
        Assert.True(doc.RootElement.GetProperty("updates").GetArrayLength() > 0);
    }
}
