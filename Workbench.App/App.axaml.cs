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

        // Also before any window exists, so it never opens in one theme and flashes to another.
        Themes.Register(this);
        Themes.Apply(SecretStore.LoadSettings().Theme);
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