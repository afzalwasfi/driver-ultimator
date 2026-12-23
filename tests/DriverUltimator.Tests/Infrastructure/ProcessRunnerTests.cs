using System.Diagnostics;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.Infrastructure;

public sealed class ProcessRunnerTests
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [Fact]
    public async Task A_program_that_leaves_a_child_holding_its_output_open_still_returns_its_exit_code()
    {
        // The shell prints a line, starts a background child that inherits the output pipe and lives for
        // about 8 seconds, and exits with 3 straight away: like an installer that leaves an updater running.
        var (shell, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/d", "/c", "echo before& start /b ping -n 9 127.0.0.1 & exit 3" })
            : ("/bin/sh", new[] { "-c", "echo before; sleep 8 & exit 3" });
        var runner = new ProcessRunner(TimeSpan.FromSeconds(1));
        var clock = Stopwatch.StartNew();

        var result = await runner.RunAsync(shell, args, TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("before", result.StandardOutput, StringComparison.Ordinal);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(6), $"Took {clock.Elapsed.TotalSeconds:0.0} s.");
    }

    [Fact]
    public async Task Output_is_read_in_full_when_the_program_closes_its_pipes()
    {
        var (shell, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/d", "/c", "echo out& echo err 1>&2& exit 0" })
            : ("/bin/sh", new[] { "-c", "echo out; echo err 1>&2" });

        var result = await new ProcessRunner().RunAsync(shell, args, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("out", result.StandardOutput.Trim());
        Assert.Equal("err", result.StandardError.Trim());
    }

    [Fact]
    public async Task A_program_that_runs_too_long_is_stopped_with_a_timeout()
    {
        var (shell, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/d", "/c", "ping -n 30 127.0.0.1" })
            : ("/bin/sh", new[] { "-c", "sleep 30" });

        await Assert.ThrowsAsync<TimeoutException>(() =>
            new ProcessRunner().RunAsync(shell, args, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Console_output_in_the_oem_code_page_is_decoded()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs cmd.exe.");

        var result = await new ProcessRunner().RunAsync(Cmd, ["/d", "/c", "echo Grüße"], TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal("Grüße", result.StandardOutput.Trim());
    }

    [Fact]
    public async Task Large_output_on_both_streams_does_not_deadlock()
    {
        // Far more than a pipe buffer on each stream, written one after the other.
        using var dir = new TempDir();
        var big = Path.Combine(dir.Path, "big.txt");
        await File.WriteAllLinesAsync(big, Enumerable.Range(0, 20_000).Select(i => $"line {i}"), TestContext.Current.CancellationToken);
        var result = OperatingSystem.IsWindows()
            ? await RunScriptAsync(dir, "big.cmd", "@type \"%~dp0big.txt\"\r\n@type \"%~dp0big.txt\" 1>&2\r\n@type \"%~dp0big.txt\"\r\n", TimeSpan.FromSeconds(60))
            : await new ProcessRunner().RunAsync("/bin/sh", ["-c", $"cat \"{big}\"; cat \"{big}\" >&2; cat \"{big}\""], TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        Assert.Equal(40_000, result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(20_000, result.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task A_timeout_kills_the_whole_process_tree()
    {
        using var dir = new TempDir();
        var marker = Path.Combine(dir.Path, "marker.txt");
        var watch = Stopwatch.StartNew();
        if (OperatingSystem.IsWindows())
        {
            await File.WriteAllTextAsync(Path.Combine(dir.Path, "inner.cmd"), "@ping -n 5 127.0.0.1 >nul\r\n@echo x> \"%~dp0marker.txt\"\r\n", TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<TimeoutException>(() =>
                RunScriptAsync(dir, "outer.cmd", "@cmd /d /c \"%~dp0inner.cmd\"\r\n@echo outer done\r\n", TimeSpan.FromSeconds(1)));
        }
        else
        {
            await Assert.ThrowsAsync<TimeoutException>(() =>
                new ProcessRunner().RunAsync("/bin/sh", ["-c", $"sh -c 'sleep 4; touch \"{marker}\"'; true"], TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"Took {watch.Elapsed}.");
        await Task.Delay(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
        Assert.False(File.Exists(marker), "A grandchild outlived the timeout.");
    }

    [Fact]
    public async Task Cancelling_stops_the_program_and_throws_OperationCanceledException()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(500));
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OperatingSystem.IsWindows()
            ? new ProcessRunner().RunAsync(Cmd, ["/d", "/c", "ping -n 30 127.0.0.1"], TimeSpan.FromSeconds(60), cts.Token)
            : new ProcessRunner().RunAsync("/bin/sh", ["-c", "sleep 30"], TimeSpan.FromSeconds(60), cts.Token));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Took {watch.Elapsed}.");
    }

    [Fact]
    public async Task An_already_cancelled_token_does_not_start_the_program()
    {
        using var dir = new TempDir();
        var marker = Path.Combine(dir.Path, "marker.txt");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OperatingSystem.IsWindows()
            ? new ProcessRunner().RunAsync(Cmd, ["/d", "/c", $"echo x> \"{marker}\""], TimeSpan.FromSeconds(30), cts.Token)
            : new ProcessRunner().RunAsync("/bin/sh", ["-c", $"touch \"{marker}\""], TimeSpan.FromSeconds(30), cts.Token));

        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Arguments_with_spaces_and_quotes_arrive_unchanged()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Needs /bin/sh to echo its arguments.");

        var result = await new ProcessRunner().RunAsync("/bin/sh", ["-c", "printf '[%s]\\n' \"$@\"", "sh", "a b", "c\"d", string.Empty, "e\\"], TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal("[a b]\n[c\"d]\n[]\n[e\\]\n", result.StandardOutput);
    }

    private static Task<ProcessResult> RunScriptAsync(TempDir dir, string name, string body, TimeSpan timeout)
    {
        var script = Path.Combine(dir.Path, name);
        File.WriteAllText(script, body);
        return new ProcessRunner().RunAsync(Cmd, ["/d", "/c", script], timeout, TestContext.Current.CancellationToken);
    }
}
