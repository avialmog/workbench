using System.Text.Json;
using Workbench.Core;

namespace Workbench.Core.Tests;

public class AppearanceTests
{
    [Fact]
    public void TheDefaultIsFollowTheSystemInFluentsOwnBlue()
    {
        var appearance = new Appearance();

        Assert.Equal(ThemeChoice.System, appearance.Theme);
        Assert.Equal(Appearance.DefaultAccent, appearance.SafeAccent);
    }

    [Theory]
    [InlineData("#000000")]
    [InlineData("not a colour")]
    [InlineData("")]
    public void AnAccentThisProgramDoesNotOfferFallsBackToTheDefault(string stored)
    {
        // A hand-edited settings file must not be able to put black behind white text, and must
        // not be able to stop the program starting either.
        Assert.Equal(Appearance.DefaultAccent, new Appearance(Accent: stored).SafeAccent);
    }

    [Fact]
    public void AnAccentFromThePaletteIsKeptWhateverItsCase()
    {
        Assert.Equal("#107c10", new Appearance(Accent: "#107c10").SafeAccent);
    }

    [Fact]
    public void TheAppearanceSurvivesTheSettingsFile()
    {
        var settings = new Settings { Appearance = new Appearance(ThemeChoice.Dark, "#8764B8") };

        var read = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings))!;

        Assert.Equal(ThemeChoice.Dark, read.Appearance.Theme);
        Assert.Equal("#8764B8", read.Appearance.Accent);
    }

    [Fact]
    public void SettingsWrittenByAVersionWithNoAppearanceStillRead()
    {
        // Upgrading must not need the file rewritten, and a missing group has to come back as
        // the default rather than as null - every reader of it assumes an object.
        var read = JsonSerializer.Deserialize<Settings>(
            """{"Azure":{"Organization":"contoso","Project":"Fabrikam","ServerUrl":"https://dev.azure.com"}}""")!;

        Assert.NotNull(read.Appearance);
        Assert.Equal(ThemeChoice.System, read.Appearance.Theme);
    }

    [Fact]
    public void SerializingDoesNotWalkTheDerivedAccent()
    {
        // The same mistake as the Jira API root: a derived property on a record is visited by the
        // serializer, and anything it computes runs whether or not it makes sense to.
        var written = JsonSerializer.Serialize(new Appearance());

        Assert.DoesNotContain("SafeAccent", written, StringComparison.Ordinal);
    }
}
