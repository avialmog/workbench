namespace Workbench.App.ViewModels;

/// <summary>
/// One accent in the list: the colour to draw and the name to read.
///
/// The name is carried beside the colour rather than left implicit because a row of six coloured
/// squares is not a usable control on its own - it cannot be read aloud, and in Hebrew the row
/// reverses, so "the third one" stops meaning anything. The colour is given as text, which is
/// what <c>SolidColorBrush</c> parses from, so this type needs nothing from Avalonia.
/// </summary>
public sealed record AccentOption(string Hex, string Name);
