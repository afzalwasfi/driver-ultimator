using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DriverUltimator.App.ViewModels;

namespace DriverUltimator.App.Views;

public partial class FindView : UserControl
{
    public FindView()
    {
        InitializeComponent();

        // Enter searches. Handled-too, because the text box may already have seen the key.
        QueryBox.AddHandler(KeyDownEvent, OnQueryKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>Puts the caret in the search box.</summary>
    public void FocusSearch(NavigationMethod method)
    {
        QueryBox.Focus(method);
        if (!string.IsNullOrEmpty(QueryBox.Text))
        {
            QueryBox.SelectAll();
        }
    }

    private void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return && DataContext is FindViewModel vm && vm.SearchCommand.CanExecute(null))
        {
            vm.SearchCommand.Execute(null);
            e.Handled = true;
        }
    }
}
