using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Workbench.App;

/// <summary>
/// What a pull request row is saying at a glance, reduced to one value.
///
/// This is a presentation concern and lives here rather than in the core: a pull request has
/// several independent facts about it - a state, a draft flag, a merge status, a set of votes -
/// and a single coloured glyph can only carry one of them. Which one wins is a decision about
/// what a person most needs to see, not a fact about the pull request, so it is made here where
/// it can be read beside the words it colours.
/// </summary>
public enum PullRequestSignal
{
    /// <summary>Completed or abandoned: nothing to do, and no colour worth spending.</summary>
    Closed,

    /// <summary>A draft. Open, but not asking for anything yet.</summary>
    Draft,

    /// <summary>Rejected, or the merge conflicts. Someone has to act before this moves.</summary>
    Blocked,

    /// <summary>A reviewer has asked the author for changes.</summary>
    WaitingForAuthor,

    /// <summary>Approved and ready as far as the votes are concerned.</summary>
    Approved,

    /// <summary>Open, with votes still outstanding.</summary>
    Open,
}

/// <summary>
/// Colours the signal glyph, on the same terms as the pipeline outcomes: only the glyph is
/// coloured and the words beside it stay in the theme's own text ink, so a row reads the same for
/// someone who cannot tell the red from the green and survives being printed in black and white.
/// The tones are deliberately the same five as <see cref="OutcomeBrushConverter"/> - a green that
/// means "fine" on one tab and a different green on the next is a worse interface than one colour
/// used twice.
/// </summary>
public sealed class PullRequestSignalBrushConverter : IValueConverter
{
    public static readonly PullRequestSignalBrushConverter Instance = new();

    private static readonly IBrush Good = new SolidColorBrush(Color.Parse("#2DA44E"));
    private static readonly IBrush Attention = new SolidColorBrush(Color.Parse("#BF8700"));
    private static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#E5534B"));
    private static readonly IBrush Live = new SolidColorBrush(Color.Parse("#4C8DF6"));
    private static readonly IBrush Quiet = new SolidColorBrush(Color.Parse("#8C959F"));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is PullRequestSignal signal
            ? signal switch
            {
                PullRequestSignal.Approved => Good,
                PullRequestSignal.WaitingForAuthor => Attention,
                PullRequestSignal.Blocked => Bad,
                PullRequestSignal.Open => Live,
                _ => Quiet,
            }
            : Quiet;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
