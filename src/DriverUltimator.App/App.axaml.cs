using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using DriverUltimator.App.Icon;
using DriverUltimator.App.Services;
using DriverUltimator.App.Settings;
using DriverUltimator.App.ViewModels;
using DriverUltimator.App.Views;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Platform;

namespace DriverUltimator.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        var options = Program.Options;
        if (options.RenderIconDirectory is { } iconDir)
        {
            IconExporter.Export(iconDir);
            if (options.IconSheetPath is { } sheet)
            {
                IconExporter.WriteContactSheet(sheet);
            }

            Console.WriteLine("icon.ico sizes: " + string.Join(", ", IconExporter.ReadIcoSizes(Path.Combine(iconDir, "icon.ico"))));
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Startup += (_, _) => Dispatcher.UIThread.Post(() => desktop.Shutdown(0));
            base.OnFrameworkInitializationCompleted();
            return;
        }

        var log = new FileAppLog();
        log.Info($"Driver Ultimator starting ({(options.Demo ? "demo" : "live")}){(options.IsScreenshot ? ", screenshot mode" : string.Empty)}");

        PlatformServices? services = null;
        Exception? startupError = null;
        try
        {
            services = PlatformFactory.Create(log, demo: options.Demo);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            log.Error("Platform services could not start", ex);
            startupError = ex;
        }

        // Screenshot mode ignores saved settings so the output is reproducible.
        var store = new SettingsStore(AppPaths.SettingsFile, log, readOnly: options.IsScreenshot);
        var vm = new MainViewModel(services, startupError, log, store, options.Demo);
        ApplyTheme(options.Theme ?? ToVariant(vm.Theme));
        vm.ThemeChanged += t => ApplyTheme(ToVariant(t));

        var window = new MainWindow(vm);
        desktop.MainWindow = window;

        window.Opened += async (_, _) =>
        {
            if (options.IsScreenshot)
            {
                await ScreenshotRunner.RunAsync(window, vm, options, desktop);
                return;
            }

            await vm.LoadMachineAsync();
            if (options.AutoScan)
            {
                await vm.ScanAsync();
            }
        };

        base.OnFrameworkInitializationCompleted();
    }

    private void ApplyTheme(ThemeVariant variant) => RequestedThemeVariant = variant;

    private static ThemeVariant ToVariant(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => ThemeVariant.Light,
        ThemePreference.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };
}
