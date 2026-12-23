namespace DriverUltimator.Cli;

/// <summary>
/// Writes progress lines to stderr as they happen. Progress&lt;T&gt; is not used: without a
/// synchronization context it posts to the thread pool, so lines would arrive out of order or after
/// the command has printed its result. Sources report in parallel, hence the lock.
/// </summary>
internal sealed class ConsoleStatus(TextWriter writer) : IProgress<string>
{
    private readonly Lock _gate = new();
    private string? _last;

    public void Report(string value)
    {
        lock (_gate)
        {
            if (value == _last)
            {
                return;
            }

            _last = value;
            writer.WriteLine(value);
        }
    }
}

/// <summary>Calls a delegate on the reporting thread, for progress that must be seen before the call returns.</summary>
internal sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
{
    private readonly Lock _gate = new();

    public void Report(T value)
    {
        lock (_gate)
        {
            report(value);
        }
    }
}
