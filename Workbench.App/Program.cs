using Avalonia;
using System;

namespace Workbench.App;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
#if DEBUG
        // Avalonia reports a failed binding through Trace and then carries on, so a converter that
        // throws shows up as a blank label and nothing else - no exception, no stack, no clue. The
        // listener below is what turned "every label is empty" into a NullReferenceException with a
        // line number. It is DEBUG-only because a windowed executable has no console to write to.
        System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.ConsoleTraceListener());
        System.Diagnostics.Trace.AutoFlush = true;
#endif
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace(Avalonia.Logging.LogEventLevel.Warning);
}
