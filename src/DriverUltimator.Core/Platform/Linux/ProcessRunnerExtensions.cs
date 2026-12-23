using System.ComponentModel;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>Helpers for running Linux tools that may not be installed.</summary>
internal static class ProcessRunnerExtensions
{
    /// <summary>
    /// Runs a tool and returns null when it could not be started (not installed or not executable),
    /// instead of throwing.
    /// </summary>
    public static async Task<ProcessResult?> TryRunAsync(this IProcessRunner runner, string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            return await runner.RunAsync(fileName, arguments, timeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Splits tool output into lines, tolerating Windows line endings.</summary>
    public static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
}
