using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Platform;

namespace DriverUltimator.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var cts = new CancellationTokenSource();

        // The first Ctrl+C asks the running command to stop and lets it tidy up (a partly
        // downloaded package is deleted). A second one ends the process the usual way.
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            if (!cts.IsCancellationRequested)
            {
                e.Cancel = true;
                cts.Cancel();
            }
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            return await CliApp.RunAsync(args, demo => PlatformFactory.Create(CreateLog(), demo), Console.Out, Console.Error, cts.Token);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>Shares the app's log folder, so a failed scan can be looked into the same way.</summary>
    private static IAppLog CreateLog()
    {
        try
        {
            return new FileAppLog();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return NullAppLog.Instance;
        }
    }
}
