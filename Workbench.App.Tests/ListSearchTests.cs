using Workbench.App.ViewModels;
using Workbench.Core;

namespace Workbench.App.Tests;

public class ListSearchTests
{
    private static readonly string[] Row = ["4821", "Export drops the last row", "Active", "Dana Levi", ""];

    [Theory]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData(null, true)]
    [InlineData("4821", true)]
    [InlineData("EXPORT", true)]
    [InlineData("dana active", true)]
    [InlineData("dana closed", false)]
    [InlineData("nothing", false)]
    public void EveryWordHasToAppearSomewhere(string? search, bool expected) =>
        Assert.Equal(expected, ListSearch.Matches(search, Row));

    [Fact]
    public void SearchingWorkItemsNarrowsTheListAndClearingItBringsTheRowsBack()
    {
        var list = new WorkItemsViewModel(new Session());
        list.Show([Item(1, "Export"), Item(2, "Import"), Item(3, "Export again")]);
        list.Selected = list.Items[2];

        list.Find = "export";

        Assert.Equal([1, 3], list.Items.Select(i => i.Item.Id));
        Assert.Equal(3, list.Selected?.Item.Id);
        Assert.Contains("2", list.StatusLine);
        Assert.Contains("3", list.StatusLine);

        list.Find = "";

        Assert.Equal([1, 2, 3], list.Items.Select(i => i.Item.Id));
        Assert.Equal(list.Status, list.StatusLine);
    }

    [Fact]
    public void ARefreshKeepsThePipelineSearchAndTheSelectedRun()
    {
        var list = new PipelinesViewModel(new Session());
        list.Show([Run(1, "web"), Run(2, "api")]);
        list.Find = "api";
        list.Selected = list.Runs[0];

        list.Show([Run(3, "web"), Run(2, "api"), Run(4, "api")]);

        Assert.Equal([2, 4], list.Runs.Select(r => r.Run.Id));
        Assert.Equal(2, list.Selected?.Run.Id);
    }

    [Fact]
    public void OpeningTheSameItemTwiceAtOnceOpensItOnce()
    {
        var opened = new List<Uri>();
        var list = new WorkItemsViewModel(new Session()) { Opener = opened.Add };
        var (one, two) = (new Uri("https://example.com/1"), new Uri("https://example.com/2"));

        list.OpenItemCommand.Execute(Item(1, "a") with { Url = one });
        list.OpenItemCommand.Execute(Item(1, "a") with { Url = one });
        list.OpenItemCommand.Execute(Item(2, "b") with { Url = two });
        list.OpenItemCommand.Execute(null);

        Assert.Equal([one, two], opened);
    }

    private static WorkItem Item(int id, string title) => new()
    {
        Id = id, Key = $"K{id}", Type = "Bug", Title = title, State = "New", IsOpen = true,
    };

    private static PipelineRun Run(int id, string pipeline) => new()
    {
        Id = id, Number = $"n{id}", PipelineName = pipeline, Outcome = RunOutcome.Succeeded,
    };
}
