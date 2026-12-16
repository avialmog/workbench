namespace Workbench.Core.Tests;

/// <summary>
/// The query text, which is the one part of the program that can be checked completely without a
/// server.
/// </summary>
public class WorkItemQueryTests
{
    [Fact]
    public void TheDefaultQueryAsksForMyOpenItemsNewestFirst()
    {
        var wiql = new WorkItemQuery().ToWiql();

        Assert.Equal(
            "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND " +
            "[System.AssignedTo] = @me AND [System.State] NOT IN ('Closed', 'Done', 'Removed', " +
            "'Resolved') ORDER BY [System.ChangedDate] DESC",
            wiql);
    }

    [Theory]
    [InlineData(WorkItemScope.AssignedToMe, "[System.AssignedTo] = @me")]
    [InlineData(WorkItemScope.CreatedByMe, "[System.CreatedBy] = @me")]
    public void EachScopeNamesItsOwnField(WorkItemScope scope, string expected)
    {
        Assert.Contains(expected, new WorkItemQuery { Scope = scope }.ToWiql(), StringComparison.Ordinal);
    }

    [Fact]
    public void AndTheProjectWideScopeAddsNoIdentityClauseAtAll()
    {
        var wiql = new WorkItemQuery { Scope = WorkItemScope.Everyone }.ToWiql();

        Assert.DoesNotContain("@me", wiql, StringComparison.Ordinal);
        // The project clause has to survive: without it the query runs across the whole
        // organization, which the project-scoped endpoint permits and nobody wants.
        Assert.Contains("[System.TeamProject] = @project", wiql, StringComparison.Ordinal);
    }

    [Fact]
    public void TheClosedStatesOfAllThreeStockProcessesAreNamed()
    {
        // Agile closes as Closed, Scrum as Done, and Resolved is Agile's second-to-last state
        // that most teams treat as finished. Naming one of them and calling it "open only" would
        // hide nothing on a Scrum project and everything on an Agile one.
        var wiql = new WorkItemQuery { OpenOnly = true }.ToWiql();

        foreach (var state in WorkItemQuery.TerminalStates)
            Assert.Contains($"'{state}'", wiql, StringComparison.Ordinal);
    }

    [Fact]
    public void AskingForEveryStateLeavesTheStateClauseOut()
    {
        Assert.DoesNotContain("[System.State]", new WorkItemQuery { OpenOnly = false }.ToWiql(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void TypesBecomeAnInClause()
    {
        Assert.Contains("[System.WorkItemType] IN ('Bug', 'User Story')",
            new WorkItemQuery { Types = ["Bug", "User Story"] }.ToWiql(), StringComparison.Ordinal);
    }

    [Fact]
    public void RecencyIsRelativeToTheServersToday()
    {
        // @today is evaluated by the server in the project's own time zone. Computing a date here
        // and sending it as a literal would be wrong by up to a day for anyone not sharing the
        // server's zone, which on a hosted organization is most people.
        Assert.Contains("[System.ChangedDate] >= @today - 14",
            new WorkItemQuery { ChangedWithinDays = 14 }.ToWiql(), StringComparison.Ordinal);
    }

    [Fact]
    public void ATitleSearchContainingAnApostropheIsEscapedRatherThanBroken()
    {
        // WIQL has no bound parameters and no backslash escape; a doubled quote is the whole of
        // its escaping. An unescaped apostrophe does not throw - it ends the string early and the
        // server rejects the rest as syntax, so the search silently fails.
        var wiql = new WorkItemQuery { TitleContains = "won't start" }.ToWiql();

        Assert.Contains("[System.Title] CONTAINS 'won''t start'", wiql, StringComparison.Ordinal);
    }

    [Fact]
    public void AndAnAttemptToCloseTheClauseAndAppendMoreIsNeutralisedTheSameWay()
    {
        var wiql = new WorkItemQuery { TitleContains = "x' OR [System.Id] > '0" }.ToWiql();

        // Asserted whole rather than by counting occurrences of [System.Id]: the SELECT clause
        // names that field too, so a count of two is correct and proves nothing either way. The
        // whole string shows the injected text sitting inside one pair of quotes with no second
        // comparison beside it.
        Assert.Equal(
            "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND " +
            "[System.AssignedTo] = @me AND [System.State] NOT IN ('Closed', 'Done', 'Removed', " +
            "'Resolved') AND [System.Title] CONTAINS 'x'' OR [System.Id] > ''0' " +
            "ORDER BY [System.ChangedDate] DESC",
            wiql);
    }

    [Fact]
    public void WhitespaceOnlySearchTextIsNotASearch()
    {
        Assert.DoesNotContain("CONTAINS", new WorkItemQuery { TitleContains = "   " }.ToWiql(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void EveryFieldTheListShowsIsAskedForByName()
    {
        // The batch endpoint returns every field a work item has when none are named, which on a
        // mature project is a few hundred per item. Each column therefore has to appear here or
        // it binds to nothing.
        Assert.Contains("System.Title", WorkItemQuery.AzureFields);
        Assert.Contains("System.AssignedTo", WorkItemQuery.AzureFields);
        Assert.Contains("System.IterationPath", WorkItemQuery.AzureFields);
        Assert.Contains("Microsoft.VSTS.Common.Priority", WorkItemQuery.AzureFields);
    }
}
