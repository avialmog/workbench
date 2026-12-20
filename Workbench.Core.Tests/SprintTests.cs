using System.Text.Json;

namespace Workbench.Core.Tests;

/// <summary>The sprint filter: where each tracker's sprints come from, and how a query asks for them.</summary>
public class SprintTests
{
    [Fact]
    public void OneSprintIsEverythingUnderItsPathInWiql()
    {
        var wiql = new WorkItemQuery { Sprints = [@"Fabrikam\Release 3\Sprint 4"] }.ToWiql();
        Assert.Contains(@"([System.IterationPath] UNDER 'Fabrikam\Release 3\Sprint 4')", wiql);
    }

    [Fact]
    public void SeveralSprintsAreOneBracketedConditionSoTheOrsCannotEscapeIt()
    {
        var wiql = new WorkItemQuery { Sprints = [@"Fab\Team A\S1", @"Fab\Team B\O'Neil"] }.ToWiql();
        Assert.Contains(
            @"AND ([System.IterationPath] UNDER 'Fab\Team A\S1' OR [System.IterationPath] UNDER 'Fab\Team B\O''Neil')",
            wiql);
    }

    [Fact]
    public void JiraSprintsAreAskedForByNumberAndAnythingElseIsQuoted()
    {
        Assert.Contains("AND sprint in (2466, 2467) ", new WorkItemQuery { Sprints = ["2466", "2467"] }.ToJql("FAB"));
        Assert.Contains("sprint in (\"12) OR (1=1\")", new WorkItemQuery { Sprints = ["12) OR (1=1"] }.ToJql("FAB"));
    }

    [Fact]
    public void NoSprintChosenLeavesBothQueriesAlone()
    {
        Assert.DoesNotContain("IterationPath", new WorkItemQuery().ToWiql());
        Assert.DoesNotContain("sprint", new WorkItemQuery().ToJql("FAB"));
    }

    [Theory]
    [InlineData(@"\Fabrikam\Iteration\Sprint 1", @"Fabrikam\Sprint 1")]
    [InlineData(@"\Fabrikam\Iteration\Release 3\Sprint 4", @"Fabrikam\Release 3\Sprint 4")]
    [InlineData(@"\Fabrikam\Iteration", "")]
    public void ATreePathBecomesTheTextAnItemsFieldHolds(string node, string field) =>
        Assert.Equal(field, AzureDevOpsClient.IterationPath(node));

    [Fact]
    public void AzureIterationsAreTheWholeTreeAndTheOneHoldingTodayIsCurrent()
    {
        using var json = JsonDocument.Parse("""
            {"path":"\\Fab\\Iteration","children":[
              {"name":"Release 3","path":"\\Fab\\Iteration\\Release 3","children":[
                {"name":"Sprint 4","path":"\\Fab\\Iteration\\Release 3\\Sprint 4",
                 "attributes":{"startDate":"2026-12-14T00:00:00Z","finishDate":"2026-12-20T00:00:00Z"}},
                {"name":"Sprint 5","path":"\\Fab\\Iteration\\Release 3\\Sprint 5",
                 "attributes":{"startDate":"2026-12-21T00:00:00Z","finishDate":"2026-12-27T00:00:00Z"}}]},
              {"name":"Backlog","path":"\\Fab\\Iteration\\Backlog"}]}
            """);

        var sprints = AzureDevOpsClient.ReadIterations(json.RootElement, new DateOnly(2026, 12, 20)).ToList();

        Assert.Equal([@"Release 3", @"Release 3\Sprint 4", @"Release 3\Sprint 5", "Backlog"], sprints.Select(s => s.Name));
        Assert.Equal(@"Fab\Release 3\Sprint 4", sprints.Single(s => s.IsCurrent).Id);
    }

    [Fact]
    public async Task JiraSprintsComeFromEveryScrumBoardOfTheProjectPageByPage()
    {
        var stub = new StubTransport()
            .Json("""{"isLast":true,"values":[{"id":7,"type":"scrum"},{"id":8,"type":"scrum"}]}""")
            .Json("""{"isLast":false,"values":[{"id":101,"name":"Sprint 4.3","state":"active","startDate":"2026-06-01T08:00:00Z"}]}""")
            .Json("""{"isLast":true,"values":[{"id":102,"name":"Sprint 6.0","state":"future","startDate":"2099-01-01T08:00:00Z"}]}""")
            .Json("""{"isLast":true,"values":[{"id":101,"name":"Sprint 4.3","state":"active"},{"id":90,"name":"Sprint 4.2","state":"closed","startDate":"2026-05-01T08:00:00Z"}]}""");

        var sprints = await stub.Jira().ListSprintsAsync();

        Assert.Equal(["Sprint 4.3", "Sprint 6.0", "Sprint 4.2"], sprints.Select(s => s.Name));
        Assert.Equal(["101"], sprints.Where(s => s.IsCurrent).Select(s => s.Id));
        Assert.Equal("/rest/agile/1.0/board", stub.Requests[0].RequestUri!.AbsolutePath);
        Assert.Contains("type=scrum", stub.Requests[0].RequestUri!.Query);
        Assert.Contains("startAt=50", stub.Requests[2].RequestUri!.Query);
        Assert.Equal("/rest/agile/1.0/board/8/sprint", stub.Requests[3].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task OnlyTheLatestFinishedJiraSprintsAreOffered()
    {
        var closed = string.Join(",", Enumerable.Range(1, 30).Select(i =>
            $$"""{"id":{{i}},"name":"S{{i}}","state":"closed","startDate":"2025-01-{{i:00}}T08:00:00Z"}"""));
        var stub = new StubTransport()
            .Json("""{"isLast":true,"values":[{"id":7}]}""")
            .Json($$"""{"isLast":true,"values":[{{closed}}]}""");

        var sprints = await stub.Jira().ListSprintsAsync();

        Assert.Equal(JiraClient.FinishedSprintsOffered, sprints.Count);
        Assert.Equal("S30", sprints[0].Name);
    }

    [Fact]
    public void SprintsAreCurrentThenComingThenFinishedThenUndated()
    {
        var now = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        Sprint S(string name, int? day, bool current = false) =>
            new(name, name, day is { } d ? now.AddDays(d) : null, null, current);

        var order = Sprint.InOrder([S("old", -30), S("undated", null), S("later", 20), S("now", -3, true), S("next", 4), S("last", -10)], now);

        Assert.Equal(["now", "next", "later", "last", "old", "undated"], order.Select(s => s.Name));
    }
}
