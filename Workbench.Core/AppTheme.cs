namespace Workbench.Core;

/// <summary>
/// How the window is coloured. Only the choice lives here, because it is saved with the other
/// settings; the colours themselves are the interface's business.
///
/// The settings file stores the number, so new themes go on the end.
/// </summary>
public enum AppTheme
{
    /// <summary>Light or dark, whichever the system is, and following it when it changes.</summary>
    System,
    Light,
    Dark,
    Midnight,
    Forest,
    Sand,
}
