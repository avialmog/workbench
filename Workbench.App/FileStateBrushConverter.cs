using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace Workbench.App;

/// <summary>
/// What a changed file is saying at a glance, reduced to one value.
///
/// Git reports two states per path - what the index holds and what the disk holds - and a single
/// coloured glyph can carry only one of them. Which one wins is a presentation decision, so it is
/// made here rather than in the core: a conflict outranks everything, then being staged, because
/// those are the two facts that change what the buttons below the list will do.
/// </summary>
public enum ChangeSignal
{
    /// <summary>A merge stopped here. Nothing else about this file matters until it is resolved.</summary>
    Conflicted,

    /// <summary>In the index: the next commit will contain it.</summary>
    Staged,

    /// <summary>Changed on disk and not staged.</summary>
    Modified,

    /// <summary>Not in the repository at all yet.</summary>
    Untracked,

    /// <summary>Matched by .gitignore. Listed, but not work.</summary>
    Ignored,
}

/// <summary>
/// Colours the change glyph from <see cref="StatusPalette"/>, on the same terms as the other two:
/// the glyph carries the colour and the words beside it stay in the theme's own text ink.
/// </summary>
public sealed class ChangeSignalBrushConverter : IValueConverter
{
    public static readonly ChangeSignalBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ChangeSignal signal
            ? signal switch
            {
                ChangeSignal.Conflicted => StatusPalette.Bad,
                ChangeSignal.Staged => StatusPalette.Good,
                ChangeSignal.Modified => StatusPalette.Attention,
                ChangeSignal.Untracked => StatusPalette.Live,
                _ => StatusPalette.Quiet,
            }
            : StatusPalette.Quiet;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
