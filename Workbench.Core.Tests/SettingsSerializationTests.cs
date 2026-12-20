using System.Text.Json;

namespace Workbench.Core.Tests;

/// <summary>
/// The settings file is written by serializing <see cref="Settings"/>, which means the serializer
/// walks every public property of it and of the two connection records inside it. That is a
/// sharper edge than it looks: a computed property that throws takes the whole save down, and a
/// computed property that does not throw ends up written to the file and read back as data.
/// </summary>
public class SettingsSerializationTests
{
    [Fact]
    public void SettingsWithNoJiraSiteCanStillBeSaved()
    {
        // The ordinary case: Azure DevOps filled in, Jira left alone. JiraConnection.ApiRoot used
        // to be serialized along with everything else, and with an empty site it evaluated
        // `new Uri("/rest/api/3/")` - a UriFormatException out of the middle of the save.
        var settings = new Settings { Azure = new Connection("contoso", "Fabrikam") };

        var json = JsonSerializer.Serialize(settings);

        Assert.Contains("contoso", json);
    }

    [Fact]
    public void OnlyTheStoredValuesAreWritten()
    {
        // Derived properties are recomputed on load, so writing them gains nothing and costs
        // something: a reader of the file cannot tell which lines are settings and which are
        // consequences, and a later change to how one is computed is silently overridden by the
        // stale copy on disk.
        var json = JsonSerializer.Serialize(new Settings
        {
            Azure = new Connection("contoso", "Fabrikam"),
            Jira = new JiraConnection("https://fabrikam.atlassian.net", "user@fabrikam.com", "FAB"),
        });

        foreach (var derived in new[]
                 {
                     nameof(Connection.ProjectRoot), nameof(Connection.OrganizationRoot),
                     nameof(Connection.IsConfigured), nameof(JiraConnection.SiteApiRoot), nameof(JiraConnection.TenantInfoUrl),
                     nameof(Settings.WorkItemsConfigured), nameof(Settings.PipelinesConfigured),
                 })
            Assert.DoesNotContain(derived, json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ASavedSettingsFileReadsBackUnchanged()
    {
        var original = new Settings
        {
            Azure = new Connection("contoso", "Fabrikam", "https://tfs.example.local/tfs"),
            Jira = new JiraConnection("https://fabrikam.atlassian.net", "user@fabrikam.com", "FAB"),
            WorkItemSource = WorkItemSourceKind.Jira,
            Appearance = new Appearance(ThemeChoice.Forest, "#038387"),
        };

        var round = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(original));

        Assert.Equal(original, round);
    }

    [Fact]
    public void TheListOfLocalRepositoriesSurvivesTheRoundTrip()
    {
        var original = new Settings
        {
            Azure = new Connection("contoso", "Fabrikam"),
            Repositories = [@"C:\Users\dana\Workbench", @"C:\Users\dana\Bridge"],
        };

        var round = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(original));

        Assert.Equal(original, round);
        Assert.Equal(original.Repositories, round!.Repositories);
    }

    [Fact]
    public void TwoSettingsHoldingEqualRepositoryListsAreEqual()
    {
        // A record compares each member with the default comparer, and the default comparer for
        // a list is reference equality - so without the explicit Equals on Settings these two
        // are unequal, and every "did anything change?" question answers yes for ever.
        var one = new Settings { Repositories = [@"C:\repo"] };
        var two = new Settings { Repositories = [@"C:\repo"] };

        Assert.Equal(one, two);
        Assert.Equal(one.GetHashCode(), two.GetHashCode());
        Assert.NotEqual(one, two with { Repositories = [@"C:\other"] });
    }
}
