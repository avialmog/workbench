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

    private static readonly IBrush Succeeded = new SolidColorBrush(Color.Parse("#2DA44E"));
    private static readonly IBrush Partly = new SolidColorBrush(Color.Parse("#BF8700"));
    private static readonly IBrush Failed = new SolidColorBrush(Color.Parse("#E5534B"));
    private static readonly IBrush Running = new SolidColorBrush(Color.Parse("#4C8DF6"));
    private static readonly IBrush Quiet = new SolidColorBrush(Color.Parse("#8C959F"));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is RunOutcome outcome
            ? outcome switch
            {
                RunOutcome.Succeeded => Succeeded,
                RunOutcome.PartiallySucceeded => Partly,
                RunOutcome.Failed => Failed,
                RunOutcome.Running => Running,
                _ => Quiet,
            }
            : Quiet;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
