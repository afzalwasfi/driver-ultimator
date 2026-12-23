using System.Globalization;
using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.Core.Infrastructure;

/// <summary>Appends to a daily log file in <see cref="AppPaths.LogDirectory"/>. Thread-safe.</summary>
public sealed class FileAppLog : IAppLog
{
    private readonly Lock _gate = new();
    private readonly string _path;

    public FileAppLog(string? directory = null)
    {
        var dir = directory ?? AppPaths.LogDirectory;
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, $"driver-ultimator-{DateTime.Now:yyyy-MM-dd}.log");
    }

    public string FilePath => _path;

    public event Action<string>? LineWritten;

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message}: {exception}");

    private void Write(string level, string message)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:HH:mm:ss.fff} {level,-5} {message}");
        lock (_gate)
        {
            try
            {
                File.AppendAllText(_path, line + Environment.NewLine);
            }
            catch (IOException)
            {
                // Logging must never break the app.
            }
        }

        LineWritten?.Invoke(line);
    }
}

/// <summary>Discards everything. For tests.</summary>
public sealed class NullAppLog : IAppLog
{
    public static NullAppLog Instance { get; } = new();

    public void Info(string message)
    {
    }

    public void Warn(string message)
    {
    }

    public void Error(string message, Exception? exception = null)
    {
    }
}
