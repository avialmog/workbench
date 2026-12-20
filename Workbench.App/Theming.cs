using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Workbench.Core;

namespace Workbench.App;

/// <summary>
/// Puts an <see cref="Appearance"/> onto the running application.
///
/// Both halves are live, and for different reasons. The variant is live because Avalonia
/// re-evaluates <c>RequestedThemeVariant</c> across the whole tree when it is set. The accent is
/// live because the brushes it overwrites are read through <c>DynamicResource</c> - the
/// stylesheet already asks for <c>AccentFillColorDefaultBrush</c> that way, and so do Fluent's own
/// control templates, so replacing the brush in the application's resources repaints everything
/// that uses it without rebuilding a window.
///
/// This is the reason the accent is a set of brush overrides rather than one colour. A single
/// <c>SystemAccentColor</c> would be read only by whatever happens to reference it directly;
/// almost nothing does, because the theme resolves its accents into named brushes at load time.
/// </summary>
public static class Theming
{
    /// <summary>
    /// Reapplied when the system variant changes under a "follow the system" setting, because the
    /// accent's light and dark forms are not the same colour and the one in use has just become
    /// wrong.
    /// </summary>
    private static Appearance current = new();

    private static bool listening;

    public static void Apply(Appearance appearance)
    {
        current = appearance;

        if (Application.Current is not { } app) return;

        app.RequestedThemeVariant = Themes.VariantOf(appearance.Theme);

        // A coloured theme's own accent is in its theme dictionary, which these overrides would
        // hide, so they are taken away rather than left over from the theme before.
        if (Themes.HasOwnAccent(appearance.Theme)) ClearAccent(app);
        else ApplyAccent(app, appearance.SafeAccent);

        if (!listening)
        {
            listening = true;
            app.ActualThemeVariantChanged += (_, _) =>
            {
                if (Application.Current is { } live && !Themes.HasOwnAccent(current.Theme))
                    ApplyAccent(live, current.SafeAccent);
            };
        }
    }

    private static void ApplyAccent(Application app, string hex)
    {
        if (!Color.TryParse(hex, out var accent)) accent = Color.Parse(Appearance.DefaultAccent);

        var dark = app.ActualThemeVariant == ThemeVariant.Dark;

        // On a dark surface the base hue is too heavy to read as text and too close to the
        // background as a fill, which is why Fluent keeps a lighter accent for dark mode rather
        // than the same one. These shifts are that, done arithmetically.
        var fill = dark ? Shift(accent, 0.10) : accent;
        var text = dark ? Shift(accent, 0.26) : Shift(accent, -0.10);

        Set(app, "SystemAccentColor", accent);
        Set(app, "SystemAccentColorLight1", Shift(accent, 0.10));
        Set(app, "SystemAccentColorLight2", Shift(accent, 0.20));
        Set(app, "SystemAccentColorLight3", Shift(accent, 0.30));
        Set(app, "SystemAccentColorDark1", Shift(accent, -0.10));
        Set(app, "SystemAccentColorDark2", Shift(accent, -0.20));
        Set(app, "SystemAccentColorDark3", Shift(accent, -0.30));

        // The named brushes are what the templates actually paint with.
        Brush(app, "AccentFillColorDefaultBrush", fill);
        Brush(app, "AccentFillColorSecondaryBrush", Fade(fill, 0.90));
        Brush(app, "AccentFillColorTertiaryBrush", Fade(fill, 0.80));
        Brush(app, "AccentTextFillColorPrimaryBrush", text);
        Brush(app, "AccentTextFillColorSecondaryBrush", text);
        Brush(app, "AccentTextFillColorTertiaryBrush", fill);
        Brush(app, "SystemControlHighlightAccentBrush", fill);
        Brush(app, "SystemControlForegroundAccentBrush", fill);
    }

    /// <summary>Every key the accent has written, so that a coloured theme can take them away.</summary>
    private static readonly HashSet<string> Written = [];

    private static void ClearAccent(Application app)
    {
        foreach (var key in Written) app.Resources.Remove(key);
        Written.Clear();
    }

    private static void Set(Application app, string key, Color value)
    {
        app.Resources[key] = value;
        Written.Add(key);
    }

    private static void Brush(Application app, string key, Color value)
    {
        app.Resources[key] = new SolidColorBrush(value);
        Written.Add(key);
    }

    /// <summary>
    /// Lightens or darkens by a fraction of the way to white or to black, in HSL, so the hue is
    /// kept. Done on lightness rather than by blending towards white in RGB because blending
    /// washes the colour out - a 30% blend of the red towards white is pink, where a 30%
    /// lightness step is still recognisably the same red.
    /// </summary>
    internal static Color Shift(Color colour, double amount)
    {
        var hsl = colour.ToHsl();
        var lightness = amount >= 0
            ? hsl.L + (1 - hsl.L) * amount
            : hsl.L * (1 + amount);

        return new HslColor(hsl.A, hsl.H, hsl.S, Math.Clamp(lightness, 0, 1)).ToRgb();
    }

    internal static Color Fade(Color colour, double opacity) =>
        new((byte)Math.Clamp(colour.A * opacity, 0, 255), colour.R, colour.G, colour.B);
}
