using Avalonia.Styling;

namespace DriverUltimator.App;

/// <summary>What the screenshot mode captures.</summary>
public enum ScreenshotState
{
    Results,
    Installing,
    Done,
    Empty,
    Scanning,
    NotElevated,
    Settings,
    Expanded,
    Stopped,
    Full,

    /// <summary>Records the whole flow (scan, results, install, done) as timed frames into the --screenshot folder.</summary>
    Tour,

    /// <summary>Find drivers before any search.</summary>
    FindStart,

    /// <summary>Find drivers: models matching a name.</summary>
    Find,

    /// <summary>Find drivers: device drivers matching a device name.</summary>
    FindDevices,

    /// <summary>Find drivers: this PC's model and its drivers.</summary>
    FindModel,

    /// <summary>Find drivers: this PC's drivers after saving them.</summary>
    FindSaved,
}

/// <summary>Command-line flags. Unknown arguments are ignored so an elevated relaunch can pass its own.</summary>
public sealed record AppOptions
{
    public bool Demo { get; init; }

    /// <summary>Theme forced from the command line. Not saved to settings.</summary>
    public ThemeVariant? Theme { get; init; }

    public bool AutoScan { get; init; }

    public string? ScreenshotPath { get; init; }

    public ScreenshotState ScreenshotState { get; init; } = ScreenshotState.Results;

    public string? RenderIconDirectory { get; init; }

    /// <summary>Hidden: with --render-icon, also write a contact sheet of every size here.</summary>
    public string? IconSheetPath { get; init; }

    public bool IsScreenshot => ScreenshotPath is not null;

    public static AppOptions Parse(IReadOnlyList<string> args)
    {
        var options = new AppOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string? Next() => i + 1 < args.Count ? args[++i] : null;

            switch (arg.ToLowerInvariant())
            {
                case "--demo":
                    options = options with { Demo = true };
                    break;
                case "--autoscan":
                    options = options with { AutoScan = true };
                    break;
                case "--theme":
                    options = options with
                    {
                        Theme = Next()?.ToLowerInvariant() switch
                        {
                            "light" => ThemeVariant.Light,
                            "dark" => ThemeVariant.Dark,
                            _ => null,
                        },
                    };
                    break;
                case "--screenshot":
                    options = options with { ScreenshotPath = Next() };
                    break;
                case "--screenshot-state":
                    options = options with
                    {
                        ScreenshotState = Next()?.ToLowerInvariant() switch
                        {
                            "installing" => ScreenshotState.Installing,
                            "done" => ScreenshotState.Done,
                            "empty" => ScreenshotState.Empty,
                            "scanning" => ScreenshotState.Scanning,
                            "not-elevated" => ScreenshotState.NotElevated,
                            "settings" => ScreenshotState.Settings,
                            "expanded" => ScreenshotState.Expanded,
                            "stopped" => ScreenshotState.Stopped,
                            "full" => ScreenshotState.Full,
                            "tour" => ScreenshotState.Tour,
                            "find-start" => ScreenshotState.FindStart,
                            "find" => ScreenshotState.Find,
                            "find-devices" => ScreenshotState.FindDevices,
                            "find-model" => ScreenshotState.FindModel,
                            "find-saved" => ScreenshotState.FindSaved,
                            _ => ScreenshotState.Results,
                        },
                    };
                    break;
                case "--render-icon":
                    options = options with { RenderIconDirectory = Next() };
                    break;
                case "--icon-sheet":
                    options = options with { IconSheetPath = Next() };
                    break;
                default:
                    break;
            }
        }

        return options;
    }
}
