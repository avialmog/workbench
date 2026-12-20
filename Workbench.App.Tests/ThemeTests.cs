using Avalonia.Media;
using Avalonia.Styling;
using Workbench.App.ViewModels;
using Workbench.Core;

namespace Workbench.App.Tests;

public class ThemeTests
{
    [Fact]
    public void EveryThemeHasAVariantOfItsOwn()
    {
        var variants = Enum.GetValues<ThemeChoice>().Select(Themes.VariantOf).ToArray();

        Assert.Equal(variants.Length, variants.Distinct().Count());
        Assert.Equal(ThemeVariant.Default, Themes.VariantOf(ThemeChoice.System));
    }

    [Fact]
    public void AThemeThisVersionDoesNotKnowFollowsTheSystem() =>
        Assert.Equal(ThemeVariant.Default, Themes.VariantOf((ThemeChoice)99));

    [Fact]
    public void TheListOffersEveryThemeInTheOrderTheSettingsStoreThem() =>
        Assert.Equal(
            Enum.GetValues<ThemeChoice>().Select(t => "setTheme" + t),
            SettingsViewModel.ThemeKeys);

    [Fact]
    public void OnlyTheColouredThemesKeepTheirOwnAccent() =>
        Assert.Equal(
            [ThemeChoice.Midnight, ThemeChoice.Forest, ThemeChoice.Sand],
            Enum.GetValues<ThemeChoice>().Where(Themes.HasOwnAccent));

    [Fact]
    public void EveryPaletteCanBeRead()
    {
        // 4.5:1 is WCAG AA for body text. Links are the accent on a window or a card, and the
        // main button is OnAccent on the accent.
        foreach (var (theme, p) in Themes.Palettes)
        {
            var ink = p.Base == ThemeVariant.Dark ? Colors.White : Colors.Black;
            foreach (var (text, behind) in new[]
                     {
                         (ink, p.Window), (ink, p.Panel), (p.Accent, p.Window), (p.Accent, p.Panel),
                         (p.OnAccent, p.Accent),
                     })
                Assert.True(Contrast(text, behind) >= 4.5, $"{theme}: {text} on {behind}");
        }
    }

    private static double Contrast(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte value)
        {
            var v = value / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }
}
