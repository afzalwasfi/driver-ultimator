using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DriverUltimator.App.ViewModels;
using DriverUltimator.Core.Models;

namespace DriverUltimator.App.Services;

/// <summary>
/// Drives the window into a state, renders it to a PNG and exits (--screenshot). Exit code 0 on
/// success, 2 if the watchdog fires, 3 if rendering fails.
/// </summary>
internal static class ScreenshotRunner
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(90);

    public static async Task RunAsync(Window window, MainViewModel vm, AppOptions options, IClassicDesktopStyleApplicationLifetime desktop)
    {
        var watchdog = new DispatcherTimer(Watchdog, DispatcherPriority.Normal, (_, _) => desktop.Shutdown(2));
        watchdog.Start();
        try
        {
            await Task.Delay(400);
            if (vm.Phase != AppPhase.Unavailable)
            {
                await DriveAsync(vm, options.ScreenshotState);
            }

            // Let layout settle and any 160 ms reveal finish.
            await Task.Delay(600);
            if (options.ScreenshotState == ScreenshotState.Full)
            {
                foreach (var scroller in window.GetVisualDescendants().OfType<ScrollViewer>())
                {
                    scroller.ScrollToEnd();
                }

                await Task.Delay(300);
            }
            Capture(window, options.ScreenshotPath!);
            desktop.Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Screenshot failed: {ex}");
            desktop.Shutdown(3);
        }
        finally
        {
            watchdog.Stop();
        }
    }

    private static async Task DriveAsync(MainViewModel vm, ScreenshotState state)
    {
        switch (state)
        {
            case ScreenshotState.Empty:
                break;
            case ScreenshotState.Scanning:
                _ = vm.ScanAsync();
                await Task.Delay(1500);
                break;
            case ScreenshotState.NotElevated:
                await vm.ScanAsync();
                vm.SimulateNotElevated();
                break;
            case ScreenshotState.Settings:
                await vm.ScanAsync();
                vm.IsSettingsOpen = true;
                break;
            case ScreenshotState.Expanded:
                await vm.ScanAsync();
                foreach (var row in vm.Items.OfType<DriverRowViewModel>().Take(2))
                {
                    row.IsExpanded = true;
                }

                break;
            case ScreenshotState.Installing:
                await vm.ScanAsync();
                var reached = new TaskCompletionSource();
                vm.InstallProgressed += () =>
                {
                    // Third item has started installing: two finished, one active, the rest waiting.
                    if (vm.RowsAtOrPast(InstallStage.Installing) >= 3)
                    {
                        reached.TrySetResult();
                    }
                };
                _ = vm.InstallAsync();
                await reached.Task;
                break;
            case ScreenshotState.Full:
                // Everything below the fold: firmware shown, Up to date expanded, the source footer.
                await vm.ScanAsync();
                vm.IncludeFirmware = true;
                foreach (var header in vm.Items.OfType<GroupHeaderViewModel>().Where(h => h.IsCollapsible).ToList())
                {
                    header.IsExpanded = true;
                }

                break;
            case ScreenshotState.Stopped:
                await vm.ScanAsync();
                var asked = false;
                vm.InstallProgressed += () =>
                {
                    // Ask to stop while the first driver is running: it must finish, the rest must not start.
                    if (!asked && vm.RowsAtOrPast(InstallStage.Downloading) >= 1)
                    {
                        asked = true;
                        vm.RequestStop();
                    }
                };
                await vm.InstallAsync();
                break;
            case ScreenshotState.Done:
                await vm.ScanAsync();
                await vm.InstallAsync();
                break;
            default:
                await vm.ScanAsync();
                break;
        }
    }

    private static void Capture(Window window, string path)
    {
        var size = new PixelSize((int)Math.Round(window.Bounds.Width), (int)Math.Round(window.Bounds.Height));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        bitmap.Render(window);
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        bitmap.Save(full, PngBitmapEncoderOptions.Default);
    }
}
