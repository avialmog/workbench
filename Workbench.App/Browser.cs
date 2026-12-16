using System;
using System.Diagnostics;

namespace Workbench.App;

/// <summary>
/// Hands a URL to whatever the machine opens URLs with.
/// </summary>
public static class Browser
{
    public static void Open(Uri url)
    {
        // UseShellExecute is what makes this the default browser rather than an attempt to run
        // the URL as a program. On .NET it defaults to false for Process.Start, so leaving it out
        // throws Win32Exception("The system cannot find the file specified") on a perfectly good
        // address.
        try
        {
            Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No browser registered, or the shell refused. Not worth interrupting the window over.
            Debug.WriteLine($"Could not open {url}: {error.Message}");
        }
    }
}
