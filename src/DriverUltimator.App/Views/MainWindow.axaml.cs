using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using DriverUltimator.App.ViewModels;

namespace DriverUltimator.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        TrySetIcon();
    }

    public MainWindow(MainViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
        viewModel.OpenUrl = async uri =>
        {
            if (Launcher is { } launcher)
            {
                await launcher.LaunchUriAsync(uri);
            }
        };
        viewModel.RequestClose += Close;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsSettingsOpen) && viewModel.IsSettingsOpen)
            {
                // Move focus into the pane once its 160 ms slide-in has finished.
                DispatcherTimer.RunOnce(() => this.FindControl<Button>("CloseSettingsButton")?.Focus(NavigationMethod.Tab), TimeSpan.FromMilliseconds(200));
            }
        };
    }

    private void TrySetIcon()
    {
        var uri = new Uri("avares://DriverUltimator/Assets/icon.ico");
        if (AssetLoader.Exists(uri))
        {
            using var stream = AssetLoader.Open(uri);
            Icon = new WindowIcon(stream);
        }
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.IsSettingsOpen = false;
        }
    }
}
