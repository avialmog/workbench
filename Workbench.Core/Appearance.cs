using System.Text.Json.Serialization;

namespace Workbench.Core;

/// <summary>Which theme the window asks for, independent of what the machine is set to.</summary>
public enum ThemeChoice
{
    /// <summary>Follow the machine, and keep following it when it changes.</summary>
    System,
    Light,
    Dark,

    // The coloured themes. Each brings its own surfaces and its own accent, laid over Light or
    // Dark. They go after the plain three because the file stores the number.
    Midnight,
    Forest,
    Sand,
}

/// <summary>
/// How the window looks. Kept apart from the connections, and saved on its own, because this is
/// the one group of settings that has nothing to prove: a theme cannot be wrong, so it must not
/// be made to wait behind a connection test the way an organization or a token does.
/// </summary>
/// <param name="Theme">Which variant to ask for.</param>
/// <param name="Accent">
/// The accent, as <c>#RRGGBB</c>. Stored as text rather than as an index into the palette so that
/// a file written by one version still means the same colour in the next - an index would quietly
/// become a different colour the day the palette is reordered. A value the program does not
/// recognise falls back to the default instead of failing to start.
/// </param>
public sealed record Appearance(
    ThemeChoice Theme = ThemeChoice.System,
    string Accent = Appearance.DefaultAccent)
{
    /// <summary>Fluent's own blue, so an upgrade changes nothing for anyone who never looks.</summary>
    public const string DefaultAccent = "#0078D4";

    /// <summary>
    /// The choices offered, in the order they are shown. Six rather than a full colour picker:
    /// every one of these is legible as a small fill behind white text and as a line of text on
    /// the page's background, in both variants, which is not true of an arbitrary colour someone
    /// drags a slider to. The names are the interface's business and live with the other strings.
    /// </summary>
    public static readonly string[] Palette =
    [
        DefaultAccent, // blue
        "#038387",     // teal
        "#107C10",     // green
        "#8764B8",     // purple
        "#CA5010",     // orange
        "#C42B1C",     // red
    ];

    /// <summary>
    /// The accent if it is one this program offers, and the default if it is not. Everything that
    /// paints with the accent goes through here, so a hand-edited settings file cannot put an
    /// unreadable colour behind white text.
    /// </summary>
    [JsonIgnore]
    public string SafeAccent =>
        Array.Exists(Palette, hex => string.Equals(hex, Accent, StringComparison.OrdinalIgnoreCase))
            ? Accent
            : DefaultAccent;
}
