using System.Diagnostics;
using DriverUltimator.Core.Infrastructure;

namespace DriverUltimator.Tests.Infrastructure;

public sealed class ProcessRunnerTests
{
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
}
