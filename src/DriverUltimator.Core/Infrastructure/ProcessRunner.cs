using System.Diagnostics;
using System.Text;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Infrastructure;

/// <summary>Runs a program with an argument list (no shell), capturing output, with a timeout.</summary>
public sealed class ProcessRunner : IProcessRunner
{
    /// <summary>How long to keep reading output after the program exits.</summary>
    public static readonly TimeSpan DefaultOutputGrace = TimeSpan.FromSeconds(3);

    private readonly TimeSpan _outputGrace;

    public ProcessRunner()
        : this(DefaultOutputGrace)
    {
    }

    /// <summary>For tests: a shorter wait for output after exit.</summary>
    internal ProcessRunner(TimeSpan outputGrace) => _outputGrace = outputGrace;

    public async Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct, string? workingDirectory = null)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (workingDirectory is not null)
        {
            psi.WorkingDirectory = workingDirectory;
        }

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        // Force English, parse-friendly output from Linux tools.
        if (!OperatingSystem.IsWindows())
        {
            psi.Environment["LC_ALL"] = "C";
            psi.Environment["LANG"] = "C";
        }

        using var process = new Process { StartInfo = psi };
        process.Start();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        // Output is read piece by piece so that whatever arrived can be kept when the pipes never close.
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var pumps = Task.WhenAll(
            PumpAsync(process.StandardOutput, stdout, readCts.Token),
            PumpAsync(process.StandardError, stderr, readCts.Token));
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Already exited.
            }

            await readCts.CancelAsync().ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException($"{Path.GetFileName(fileName)} did not finish within {timeout.TotalSeconds:0} seconds.");
        }

        // A program the installer started and left running (an updater, a tray app) inherits the output
        // pipes and keeps them open long after the installer itself has exited, so stop waiting for them.
        try
        {
            await pumps.WaitAsync(_outputGrace, CancellationToken.None).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Not awaited: a read blocked on a pipe may ignore cancellation; it ends when the pipe closes or
            // the process object is disposed, and the reader only appends under the lock below.
            await readCts.CancelAsync().ConfigureAwait(false);
        }

        return new ProcessResult(process.ExitCode, Snapshot(stdout), Snapshot(stderr));
    }

    private static async Task PumpAsync(StreamReader reader, StringBuilder sink, CancellationToken ct)
    {
        var buffer = new char[4096];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                lock (sink)
                {
                    sink.Append(buffer, 0, read);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Stopped waiting, or the pipe was closed under us: keep what was read.
        }
    }

    private static string Snapshot(StringBuilder sink)
    {
        lock (sink)
        {
            return sink.ToString();
        }
    }
}
