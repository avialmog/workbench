using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Workbench.Core;

namespace Workbench.App;

/// <summary>
/// Colours the outcome glyph.
///
/// Only the glyph is coloured; the word beside it stays in the theme's own text ink. That is
/// deliberate - colour alone never carries the state, so the list reads the same for someone who
/// cannot tell the red from the green, and a run's state survives being printed in black and
/// white. The tones are mid-range so they hold up against both the light and the dark surface,
/// rather than being chosen against one and washing out on the other.
/// </summary>
public sealed class OutcomeBrushConverter : IValueConverter
{
    public static readonly OutcomeBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is RunOutcome outcome
            ? outcome switch
            {
                RunOutcome.Succeeded => StatusPalette.Good,
                RunOutcome.PartiallySucceeded => StatusPalette.Attention,
                RunOutcome.Failed => StatusPalette.Bad,
                RunOutcome.Running => StatusPalette.Live,
                _ => StatusPalette.Quiet,
            }
            : StatusPalette.Quiet;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
