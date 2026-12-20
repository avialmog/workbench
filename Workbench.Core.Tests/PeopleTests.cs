using System.Net;

namespace Workbench.Core.Tests;

/// <summary>The list of people, and asking for one person's work.</summary>
public class PeopleTests
{
    [Fact]
    public async Task AzurePeopleAreEveryTeamsMembersOnceEachAndReadOnce()
    {
        var stub = new StubTransport()
            .Json("""{"value":[{"id":"t1","name":"A"},{"id":"t2","name":"B"}]}""")
            .Json("""{"value":[{"identity":{"displayName":"Noa Cohen","uniqueName":"noa@x"}},{"identity":{"displayName":"A group","uniqueName":"g","isContainer":true}}]}""")
            .Json("""{"value":[{"identity":{"displayName":"Dana Levi","uniqueName":"dana@x"}},{"identity":{"displayName":"Noa Cohen","uniqueName":"NOA@x"}}]}""");
        var client = stub.Client();

        Assert.Equal([new("dana@x", "Dana Levi"), new("noa@x", "Noa Cohen")], await client.ListPeopleAsync());
        await client.ListPeopleAsync();

        Assert.Equal(3, stub.Requests.Count);
        Assert.StartsWith("https://dev.azure.com/contoso/_apis/projects/Fabrikam/teams/t1/members",
            stub.Requests[1].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task JiraPeopleAreReadUntilAnEmptyPageBecauseAShortOneIsNotTheLast()
    {
        var stub = new StubTransport()
            .Json("""[{"accountId":"1","displayName":"Noa"}]""")
            .Json("""[{"accountId":"2","displayName":"Dana"}]""")
            .Json("[]");

        Assert.Equal(["Dana", "Noa"], (await stub.Jira().ListPeopleAsync()).Select(p => p.Name));
        Assert.Contains("startAt=200", stub.Requests[1].RequestUri!.Query);
    }

    [Fact]
    public void OnePersonTakesThePlaceOfTheScopeInBothLanguages()
    {
        var query = new WorkItemQuery { Scope = WorkItemScope.AssignedToMe, AssignedTo = "o'neil@x" };
        Assert.Contains("[System.AssignedTo] = 'o''neil@x'", query.ToWiql());
        Assert.DoesNotContain("@me", query.ToWiql());
        Assert.Contains("assignee = \"o'neil@x\"", query.ToJql("FAB"));
        Assert.DoesNotContain("currentUser", query.ToJql("FAB"));
    }

    [Fact]
    public async Task RunsCanBeOnePersons()
    {
        var stub = new StubTransport().Respond(HttpStatusCode.OK, """{"value":[]}""");
        await stub.Client().GetRunsAsync(requestedFor: "dana@x");
        Assert.Contains("requestedFor=dana%40x", stub.Requests[0].RequestUri!.AbsoluteUri);
    }
}
