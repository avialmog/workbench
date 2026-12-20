using System.Text.Json;

namespace Workbench.Core.Tests;

/// <summary>The state filter, and queries the person writes.</summary>
public class CustomQueryTests
{
    [Fact]
    public void AChosenStateReplacesOpenOnlyInBothLanguages()
    {
        var query = new WorkItemQuery { OpenOnly = true, States = ["Closed", "Won't fix"] };

        Assert.Contains("[System.State] IN ('Closed', 'Won''t fix')", query.ToWiql());
        Assert.DoesNotContain("NOT IN", query.ToWiql());
        Assert.Contains("status in (\"Closed\", \"Won't fix\")", query.ToJql("FAB"));
        Assert.DoesNotContain("statusCategory", query.ToJql("FAB"));
    }

    [Fact]
    public async Task AzureStatesAreGatheredFromEveryTypeOnce()
    {
        var stub = new StubTransport().Json("""
            {"value":[
              {"name":"Bug","states":[{"name":"New"},{"name":"Closed"}]},
              {"name":"Test Plan","states":[{"name":"Inactive"},{"name":"New"}]},
              {"name":"Older server"}]}
            """);

        Assert.Equal(["Closed", "Inactive", "New"], await stub.Client().ListStatesAsync());
    }

    [Fact]
    public async Task JiraStatesAreGatheredFromEveryTypeOnce()
    {
        var stub = new StubTransport().Json("""
            [{"name":"Bug","statuses":[{"name":"To Do"},{"name":"Shipped"}]},
             {"name":"Story","statuses":[{"name":"To Do"}]}]
            """);

        Assert.Equal(["Shipped", "To Do"], await stub.Jira().ListStatesAsync());
    }

    [Fact]
    public async Task AWrittenQueryIsSentExactlyAsWritten()
    {
        const string wiql = "SELECT [System.Id] FROM WorkItems WHERE [System.Title] CONTAINS 'a \"b\"'";
        var azure = new StubTransport().Json("""{"workItems":[]}""");
        await azure.Client().RunQueryAsync(wiql);
        Assert.Equal(wiql, JsonDocument.Parse(azure.Bodies[0]).RootElement.GetProperty("query").GetString());

        const string jql = "project = FAB ORDER BY priority";
        var jira = new StubTransport().Json("""{"issues":[]}""");
        await jira.Jira().RunQueryAsync(jql);
        Assert.Equal(jql, JsonDocument.Parse(jira.Bodies[0]).RootElement.GetProperty("jql").GetString());
    }

    [Fact]
    public async Task AQueryOverLinksSaysSoRatherThanLookingEmpty()
    {
        var stub = new StubTransport().Json("""{"queryType":"tree","workItemRelations":[]}""");

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Client().RunQueryAsync("SELECT [System.Id] FROM WorkItemLinks"));

        Assert.Contains("flat query", error.Message);
    }
}
