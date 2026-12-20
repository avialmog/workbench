using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Workbench.Core;

namespace Workbench.App;

/// <summary>
/// One coloured theme: the handful of colours that make it, laid over Light or Dark.
///
/// Everything not named here - text, control fills, the error and success backgrounds - is
/// inherited from the base. That works because those are mostly translucent black or white, so
/// they take on the tint of whatever surface is under them.
/// </summary>
/// <param name="Window">Behind the lists.</param>
/// <param name="Panel">The header, the sidebars, the cards and the drop-downs.</param>
/// <param name="Stroke">The hairlines between them.</param>
/// <param name="Accent">The main button, links and selection.</param>
/// <param name="OnAccent">Text on top of the accent.</param>
internal sealed record Palette(
    ThemeVariant Base, Color Window, Color Panel, Color Stroke, Color Accent, Color OnAccent);

/// <summary>
/// The themes, and the one place that changes between them.
///
/// Each coloured theme is an Avalonia <see cref="ThemeVariant"/> of its own that inherits from
/// Light or Dark, so switching is the same single assignment the built-in two need and every
/// DynamicResource in the window follows it live.
/// </summary>
public static class Themes
{
    internal static readonly IReadOnlyDictionary<ThemeChoice, Palette> Palettes =
        new Dictionary<ThemeChoice, Palette>
        {
            [ThemeChoice.Midnight] = new(ThemeVariant.Dark,
                Window: Color.Parse("#0F172A"), Panel: Color.Parse("#17213A"),
                Stroke: Color.Parse("#2B3A5C"), Accent: Color.Parse("#8AB4FF"),
                OnAccent: Color.Parse("#0B1220")),
            [ThemeChoice.Forest] = new(ThemeVariant.Dark,
                Window: Color.Parse("#101B16"), Panel: Color.Parse("#182720"),
                Stroke: Color.Parse("#2C4438"), Accent: Color.Parse("#7BD3A0"),
                OnAccent: Color.Parse("#08130D")),
            [ThemeChoice.Sand] = new(ThemeVariant.Light,
                Window: Color.Parse("#FBF6EC"), Panel: Color.Parse("#F2E9D8"),
                Stroke: Color.Parse("#DCCDB2"), Accent: Color.Parse("#8A4B14"),
                OnAccent: Color.Parse("#FFFFFF")),
        };

    private static readonly Dictionary<ThemeChoice, ThemeVariant> Variants = BuildVariants();

    /// <summary>
    /// Whether the theme has an accent of its own. Those are chosen with their surfaces, for
    /// contrast against them, so the accent picked in the settings is not laid over them.
    /// </summary>
    public static bool HasOwnAccent(ThemeChoice theme) => Palettes.ContainsKey(theme);

    /// <summary>Adds the coloured themes to the application. Called once, before any window.</summary>
    public static void Register(Application app)
    {
        foreach (var (theme, palette) in Palettes)
            app.Resources.ThemeDictionaries[Variants[theme]] = Resources(palette);
    }

    /// <summary>
    /// A number this version does not know - a file from a newer one, or edited by hand - falls
    /// back to following the system rather than stopping the window from opening.
    /// </summary>
    internal static ThemeVariant VariantOf(ThemeChoice theme) => theme switch
    {
        ThemeChoice.Light => ThemeVariant.Light,
        ThemeChoice.Dark => ThemeVariant.Dark,
        _ => Variants.TryGetValue(theme, out var variant) ? variant : ThemeVariant.Default,
    };

    private static Dictionary<ThemeChoice, ThemeVariant> BuildVariants()
    {
        var variants = new Dictionary<ThemeChoice, ThemeVariant>();
        foreach (var (theme, palette) in Palettes)
            variants[theme] = new ThemeVariant(theme.ToString(), palette.Base);
        return variants;
    }

    /// <summary>
    /// The palette under the names the Fluent theme looks its colours up by. Both the colour and
    /// its brush are given, because some of the theme's own brushes are already built by the time
    /// a colour could be replaced underneath them.
    /// </summary>
    private static ResourceDictionary Resources(Palette palette)
    {
        var resources = new ResourceDictionary();

        void Set(string name, Color color)
        {
            resources[name] = color;
            resources[name + "Brush"] = new SolidColorBrush(color);
        }

        void SetBrush(string name, Color color) => resources[name] = new SolidColorBrush(color);

        Color Faded(Color color, double opacity) =>
            Color.FromArgb((byte)(opacity * 255), color.R, color.G, color.B);

        Set("SolidBackgroundFillColorBase", palette.Window);
        Set("SolidBackgroundFillColorSecondary", palette.Panel);
        Set("SolidBackgroundFillColorTertiary", palette.Panel);
        Set("SolidBackgroundFillColorQuarternary", palette.Panel);
        Set("CardStrokeColorDefault", palette.Stroke);
        resources["SystemRegionColor"] = palette.Window;
        SetBrush("ApplicationPageBackgroundThemeBrush", palette.Window);
        SetBrush("ComboBoxDropDownBackground", palette.Panel);
        SetBrush("ComboBoxDropDownBorderBrush", palette.Stroke);

        foreach (var shade in new[] { "", "Light1", "Light2", "Light3", "Dark1", "Dark2", "Dark3" })
            resources["SystemAccentColor" + shade] = palette.Accent;

        SetBrush("AccentFillColorDefaultBrush", palette.Accent);
        SetBrush("AccentFillColorSecondaryBrush", Faded(palette.Accent, 0.9));
        SetBrush("AccentFillColorTertiaryBrush", Faded(palette.Accent, 0.8));
        SetBrush("AccentTextFillColorPrimaryBrush", palette.Accent);
        SetBrush("AccentTextFillColorSecondaryBrush", palette.Accent);
        SetBrush("AccentTextFillColorTertiaryBrush", Faded(palette.Accent, 0.8));
        Set("TextOnAccentFillColorPrimary", palette.OnAccent);
        Set("TextOnAccentFillColorSecondary", Faded(palette.OnAccent, 0.8));

        SetBrush("AccentButtonBackground", palette.Accent);
        SetBrush("AccentButtonBackgroundPointerOver", Faded(palette.Accent, 0.9));
        SetBrush("AccentButtonBackgroundPressed", Faded(palette.Accent, 0.8));
        SetBrush("AccentButtonForeground", palette.OnAccent);
        SetBrush("AccentButtonForegroundPointerOver", palette.OnAccent);
        SetBrush("AccentButtonForegroundPressed", Faded(palette.OnAccent, 0.8));

        // Controls whose brushes are fixed when the theme loads, and so keep the base accent unless
        // they are named.
        foreach (var part in new[] { "Fill", "Stroke" })
        {
            SetBrush($"CheckBoxCheckBackground{part}Checked", palette.Accent);
            SetBrush($"CheckBoxCheckBackground{part}CheckedPointerOver", Faded(palette.Accent, 0.9));
            SetBrush($"CheckBoxCheckBackground{part}CheckedPressed", Faded(palette.Accent, 0.8));
        }

        foreach (var state in new[] { "", "PointerOver", "Pressed" })
            SetBrush("CheckBoxCheckGlyphForegroundChecked" + state, palette.OnAccent);

        SetBrush("TabItemHeaderPillFill", palette.Accent);
        SetBrush("ComboBoxItemPillFill", palette.Accent);
        SetBrush("ListViewItemSelectionIndicatorFill", palette.Accent);
        SetBrush("ProgressBarForeground", palette.Accent);

        return resources;
    }
}
