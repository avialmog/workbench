using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Workbench.App.ViewModels;

namespace Workbench.App.Views;

public partial class WorkItemsView : UserControl
{
    public WorkItemsView()
    {
        InitializeComponent();

        // Told even when the list has handled the key itself, which it does with Enter.
        List.AddHandler(KeyDownEvent, OnRowKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Rows.RowOf(e.Source) is WorkItemRow row) row.ToggleCommand.Execute(null);
    }

    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is ListBoxItem { DataContext: WorkItemRow row })
            row.ToggleCommand.Execute(null);
    }

    private void OnOpenedKeyDown(object? sender, KeyEventArgs e) => Rows.KeepKeys(e);
}
