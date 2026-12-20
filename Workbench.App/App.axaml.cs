using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Workbench.App.ViewModels;
using Workbench.App.Views;
using Workbench.Core;

namespace Workbench.App;

public partial class App : Application
{
    public override void Initialize()
    {
        // Before any window exists, because the first thing drawn already formats dates. The
        // window opens in English regardless of what the machine is set to, so the culture has
        // to be told that rather than inherited.
        Localization.ApplyCulture();
        AvaloniaXamlLoader.Load(this);

        Themes.Register(this);
        // After the load, not before: the accent works by overriding brushes the theme defines,
        // and the theme does not exist until its styles are in. Before the first window, though,
        // so nothing is drawn in one accent and repainted in another.
        Theming.Apply(SecretStore.LoadSettings().Appearance);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainViewModel(),
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}