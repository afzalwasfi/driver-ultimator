using Avalonia;
using Avalonia.Media;

namespace DriverUltimator.App;

internal static class Program
{
    public static AppOptions Options { get; private set; } = new();

    // Don't touch Avalonia or anything that needs a SynchronizationContext before AppMain runs.
    [STAThread]
    public static int Main(string[] args)
    {
        Options = AppOptions.Parse(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .With(new FontManagerOptions { DefaultFamilyName = "avares://DriverUltimator/Assets/Fonts#IBM Plex Sans" })
            .LogToTrace();
}
