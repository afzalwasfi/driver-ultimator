using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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

        // Remember how the user last drove the app, so focus moved for them only shows a ring for keyboard use.
        AddHandler(KeyDownEvent, (_, _) => _lastInputWasKeyboard = true, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => _lastInputWasKeyboard = false, RoutingStrategies.Tunnel);

        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsSettingsOpen) && viewModel.IsSettingsOpen)
            {
                // Move focus into the pane once its 160 ms slide-in has finished.
                var method = _lastInputWasKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer;
                DispatcherTimer.RunOnce(() => this.FindControl<Button>("CloseSettingsButton")?.Focus(method), TimeSpan.FromMilliseconds(200));
            }
        };
    }

    private bool _lastInputWasKeyboard;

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
