using Workbench.App.ViewModels;
using Workbench.Core;

namespace Workbench.App.Tests;

public class ListSortTests
{
    [Fact]
    public void ASecondClickOnTheSameHeadingTurnsItRound()
    {
        var sort = new ListSort("changed", true).Click("title", false);
        Assert.Equal(("▲", ""), (sort["title"], sort["changed"]));

        Assert.Equal("▼", sort.Click("title", false)["title"]);
    }

    [Theory]
    [InlineData(false, "a,B,c,,")]
    [InlineData(true, "c,B,a,,")]
    public void BlanksGoLastBothWaysAndCaseDoesNotMatter(bool descending, string expected) =>
        Assert.Equal(expected, string.Join(",",
            new ListSort("x", descending).Apply(["", "c", "a", "", "B"], s => s)));

    [Fact]
    public void JiraKeysSortByTheirNumberRatherThanAsText()
    {
        var list = new WorkItemsViewModel(new Session());
        list.Show([Item("FAB-10"), Item("FAB-9"), Item("ABC-200")]);

        list.SortByCommand.Execute("id");

        Assert.Equal(["ABC-200", "FAB-9", "FAB-10"], list.Items.Select(i => i.Item.Key));
    }

    [Fact]
    public void EveryHeadingInTheMarkupSortsByAColumnTheListKnows()
    {
        // The column is a bare string in the XAML. One that nothing recognises would leave a
        // heading that shows an arrow and moves nothing.
        foreach (var column in new[] { "title", "id", "type", "sprint", "state", "assigned", "reporter", "changed" })
            WorkItemsViewModel.SortKey(column, Item("FAB-1"));

        foreach (var column in new[] { "pipeline", "run", "branch", "outcome", "took", "queued", "for" })
            PipelinesViewModel.SortKey(column, new(Run(1, null)));

        Assert.Throws<ArgumentOutOfRangeException>(() => WorkItemsViewModel.SortKey("typo", Item("FAB-1")));
        Assert.Throws<ArgumentOutOfRangeException>(() => PipelinesViewModel.SortKey("typo", new(Run(1, null))));
    }

    [Fact]
    public void ARefreshKeepsTheSortAndRunsThatNeverStartedGoLast()
    {
        var list = new PipelinesViewModel(new Session());
        list.SortByCommand.Execute("took");

        list.Show([Run(1, null), Run(2, 5), Run(3, 60)]);

        Assert.Equal([3, 2, 1], list.Runs.Select(r => r.Run.Id));
    }

    private static WorkItem Item(string key) => new()
    {
        Id = 1, Key = key, Type = "Bug", Title = key, State = "New", IsOpen = true,
    };

    private static PipelineRun Run(int id, int? minutes) => new()
    {
        Id = id, Number = $"n{id}", PipelineName = "web", Outcome = RunOutcome.Succeeded,
        StartedAt = minutes is null ? null : DateTimeOffset.UnixEpoch,
        FinishedAt = minutes is { } m ? DateTimeOffset.UnixEpoch.AddMinutes(m) : null,
    };
}
