using System;
using Avalonia.Media;
using Workbench.App;
using Workbench.Core;

namespace Workbench.App.Tests;

public class ThemingTests
{
    [Fact]
    public void EveryAccentInThePaletteHasAName()
    {
        // The names are a parallel array in the view model, which is the kind of pairing that
        // goes wrong silently: a seventh colour with no seventh key shows the key itself.
        var named = typeof(ViewModels.SettingsViewModel)
            .GetField("AccentKeys", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null) as string[];

        Assert.NotNull(named);
        Assert.Equal(Appearance.Palette.Length, named!.Length);

        foreach (var key in named)
        {
            Assert.NotEqual(key, Localization.Strings[key]);
        }
    }

    [Fact]
    public void EveryAccentParsesAsAColour()
    {
        foreach (var hex in Appearance.Palette)
            Assert.True(Color.TryParse(hex, out _), hex);
    }

    [Fact]
    public void LighteningAndDarkeningKeepTheHue()
    {
        // Shifting lightness rather than blending towards white is the whole point: a blend turns
        // the red into pink, which is a different colour wearing the same name.
        var red = Color.Parse("#C42B1C");

        var lighter = Theming.Shift(red, 0.3);
        var darker = Theming.Shift(red, -0.3);

        // Within a degree, not exactly: the result is rounded back into 8-bit RGB, and that
        // quantisation moves the hue a fraction of a degree. A whole degree of drift would be a
        // real shift; 0.2 of one is the colour surviving a round trip through a byte.
        Assert.True(Math.Abs(red.ToHsl().H - lighter.ToHsl().H) < 1.0);
        Assert.True(Math.Abs(red.ToHsl().H - darker.ToHsl().H) < 1.0);
        Assert.True(lighter.ToHsl().L > red.ToHsl().L);
        Assert.True(darker.ToHsl().L < red.ToHsl().L);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(-1.0)]
    [InlineData(5.0)]
    public void AnExtremeShiftStaysAColour(double amount)
    {
        var shifted = Theming.Shift(Color.Parse("#0078D4"), amount);

        Assert.InRange(shifted.ToHsl().L, 0, 1);
        Assert.Equal(255, shifted.A);
    }
}
