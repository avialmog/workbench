using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Workbench.App.ViewModels;

namespace Workbench.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Fills the path box from a folder picker.
    ///
    /// It lives here rather than in the view model because the picker belongs to the window:
    /// reaching it needs the TopLevel this control is in, and a view model that knows about
    /// TopLevel is a view model that cannot be constructed in a test. All this does is write
    /// text into the box - the view model still decides, by asking git, whether that text names
    /// a repository.
    /// </summary>
    private async void BrowseForRepository(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (DataContext is not SettingsViewModel settings) return;
            if (TopLevel.GetTopLevel(this) is not { } window) return;

            var chosen = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Localization.Strings["setBrowseTitle"],
                AllowMultiple = false,
            });

            if (chosen.Count > 0) settings.RepositoryEntry = chosen[0].Path.LocalPath;
        }
        catch (Exception error)
        {
            // An async void handler that throws takes the process down, and a folder picker is
            // the kind of thing that fails for reasons outside this program - a shell extension,
            // a drive that went away. Saying so in the box the add button reports through keeps
            // it in front of the person and out of the crash handler.
            if (DataContext is SettingsViewModel settings) settings.RepositoryError = error.Message;
        }
    }
}
