using Avalonia.Media;

namespace Workbench.App;

/// <summary>
/// The five status colours, in one place.
///
/// They are named for what they mean rather than for what they are, because the point of having
/// exactly five is that a green on the pipelines tab and a green on the pull requests tab say the
/// same thing. Written as fixed values rather than theme resources for the same reason the
/// comment in Styles.axaml gives: a build's outcome and a file's state mean the same under either
/// theme, so these are the only colours in the program that do not follow it. The tones are
/// mid-range so they hold against both the light and the dark surface instead of being chosen
/// against one and washing out on the other.
///
/// Nothing in this program carries meaning by colour alone. Every glyph these tint sits beside a
/// word in the theme's own text ink, so a list reads the same for someone who cannot tell the red
/// from the green, and survives being printed in black and white.
/// </summary>
public static class StatusPalette
{
    /// <summary>Finished well: succeeded, approved, staged.</summary>
    public static readonly IBrush Good = new SolidColorBrush(Color.Parse("#2DA44E"));

    /// <summary>Wants a person: partly succeeded, waiting for the author, modified on disk.</summary>
    public static readonly IBrush Attention = new SolidColorBrush(Color.Parse("#BF8700"));

    /// <summary>Stopped: failed, rejected, conflicted.</summary>
    public static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#E5534B"));

    /// <summary>Happening, or new: running, open, added.</summary>
    public static readonly IBrush Live = new SolidColorBrush(Color.Parse("#4C8DF6"));

    /// <summary>Nothing to say about it: closed, unknown, ignored.</summary>
    public static readonly IBrush Quiet = new SolidColorBrush(Color.Parse("#8C959F"));
}
