using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Workbench.App.ViewModels;

namespace Workbench.App.Views;

public partial class PipelinesView : UserControl
{
    public PipelinesView()
    {
        InitializeComponent();
        List.AddHandler(KeyDownEvent, OnRowKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Rows.RowOf(e.Source) is RunRow row) row.ToggleCommand.Execute(null);
    }

    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is ListBoxItem { DataContext: RunRow row })
            row.ToggleCommand.Execute(null);
    }

    private void OnOpenedKeyDown(object? sender, KeyEventArgs e) => Rows.KeepKeys(e);
}
