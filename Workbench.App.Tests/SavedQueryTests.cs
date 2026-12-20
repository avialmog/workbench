using Workbench.App.ViewModels;
using Workbench.Core;

namespace Workbench.App.Tests;

public sealed class SavedQueryTests : IDisposable
{
    private readonly string previous = SecretStore.Directory;
    private readonly string directory = Path.Combine(Path.GetTempPath(), "workbench-" + Guid.NewGuid().ToString("N"));

    public SavedQueryTests() => SecretStore.Directory = directory;

    public void Dispose()
    {
        SecretStore.Directory = previous;
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    private static WorkItemsViewModel Open()
    {
        var list = new WorkItemsViewModel(new Session());
        list.OnSessionChanged();
        return list;
    }

    private static void Save(WorkItemsViewModel list, string name, string text)
    {
        list.QueryName = name;
        list.CustomQuery = text;
        list.SaveQueryCommand.Execute(null);
    }

    [Fact]
    public void ASavedQueryIsThereNextTimeAndOpensWithItsText()
    {
        Save(Open(), " Mine ", "SELECT 'שלום'");

        var next = Open();
        next.UseSavedQueryCommand.Execute(Assert.Single(next.SavedQueries));

        Assert.True(next.IsCustomQuery);
        Assert.Equal(("Mine", "SELECT 'שלום'"), (next.QueryName, next.CustomQuery));
        Assert.True(next.IsSavedQuery);
    }

    [Fact]
    public void SavingUnderTheSameNameReplacesIt()
    {
        var list = Open();
        Save(list, "Mine", "one");
        Save(list, "mine", "two");
        Assert.Equal("two", Assert.Single(list.SavedQueries).Text);
    }

    [Fact]
    public void TheOtherTrackersQueriesAreHiddenAndSurviveASaveAndADelete()
    {
        var jira = new SavedQuery("Mine", "project = FAB", WorkItemSourceKind.Jira);
        SavedQueryStore.Save([jira]);

        var azure = Open();
        Assert.Empty(azure.SavedQueries);
        Save(azure, "Mine", "SELECT");
        azure.DeleteQueryCommand.Execute(null);

        Assert.Equal("SELECT", azure.CustomQuery);
        Assert.Equal([jira], SavedQueryStore.Load());
    }

    [Fact]
    public void AQueryWithNoNameIsNotSaved()
    {
        var list = Open();
        Save(list, " ", "SELECT");
        Assert.NotNull(list.Error);
        Assert.Empty(SavedQueryStore.Load());
    }

    [Fact]
    public void AnUnreadableFileIsSetAsideRatherThanWrittenOver()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "queries.json"), "[{ broken");

        Save(Open(), "Mine", "SELECT");

        Assert.Equal("[{ broken", File.ReadAllText(Path.Combine(directory, "queries.json.unreadable")));
        Assert.Single(SavedQueryStore.Load());
    }
}
