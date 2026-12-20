using System.Net;
using System.Text.Json;

namespace Workbench.Core.Tests;

public class WorkItemReadingTests
{
    private static string Wiql(params int[] ids) =>
        $$"""{"queryType":"flat","workItems":[{{string.Join(",", ids.Select(id => $"{{\"id\":{id}}}"))}}]}""";

    private static string Batch(params string[] items) =>
        $$"""{"count":{{items.Length}},"value":[{{string.Join(",", items)}}]}""";

    private static string Item(int id, string title, string state = "Active",
        string type = "Bug", string? assigned = """{"displayName":"Dana Rivers"}""")
    {
        var fields = new List<string>
        {
            $"\"System.WorkItemType\":\"{type}\"",
            $"\"System.Title\":\"{title}\"",
            $"\"System.State\":\"{state}\"",
            "\"System.ChangedDate\":\"2026-12-14T08:31:02.1Z\"",
            "\"System.CreatedDate\":\"2026-11-02T13:00:00Z\"",
            // Two backslashes in the JSON text, which is one in the iteration path.
            "\"System.IterationPath\":\"Fabrikam\\\\Release 4\\\\Sprint 12\"",
            "\"System.Tags\":\"regression; customer\"",
            "\"Microsoft.VSTS.Common.Priority\":2",
        };

        // Absent entirely when nobody is assigned, which is how the API sends it - not null.
        if (assigned is not null) fields.Insert(3, $"\"System.AssignedTo\":{assigned}");

        return $"{{\"id\":{id},\"rev\":3,\"fields\":{{{string.Join(",", fields)}}}}}";
    }

    [Fact]
    public async Task TheFieldsDictionaryIsFlattenedIntoTheColumnsTheListShows()
    {
        var stub = new StubTransport().Json(Wiql(412)).Json(Batch(Item(412, "Export times out")));

        var items = await stub.Client().GetWorkItemsAsync(new WorkItemQuery());

        var item = Assert.Single(items);
        Assert.Equal(412, item.Id);
        Assert.Equal("Bug", item.Type);
        Assert.Equal("Export times out", item.Title);
        Assert.Equal("Active", item.State);
        Assert.Equal("Dana Rivers", item.AssignedTo);
        Assert.Equal("2", item.Priority);
        // No separate key in Azure DevOps: the number is what people quote.
        Assert.Equal("412", item.Key);
        Assert.Equal("https://dev.azure.com/contoso/Fabrikam/_workitems/edit/412", item.Url!.ToString());
        Assert.Equal("Sprint 12", item.Sprint);
        Assert.True(item.IsOpen);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 8, 31, 2, 100, TimeSpan.Zero), item.ChangedDate);
    }

    [Fact]
    public async Task AnIdentityFieldIsReadWhetherItIsAnObjectOrABareString()
    {
        // The hosted service sends an object with a display name. An older server, and a field
        // written by some integrations, sends the string on its own. Reading only the object form
        // leaves every assignee column blank, which looks like missing data rather than a bug.
        var stub = new StubTransport()
            .Json(Wiql(1, 2, 3))
            .Json(Batch(
                Item(1, "object form"),
                Item(2, "string form", assigned: "\"Lee Park\""),
                Item(3, "nobody", assigned: null)));

        var items = await stub.Client().GetWorkItemsAsync(new WorkItemQuery());

        Assert.Equal(["Dana Rivers", "Lee Park", ""], items.Select(i => i.AssignedTo));
    }

    [Fact]
    public async Task AnEmptyQueryResultSkipsTheSecondCallEntirely()
    {
        // workitemsbatch with an empty id list is a 400, so a query that matched nothing has to
        // stop rather than ask.
        var stub = new StubTransport().Json("""{"queryType":"flat","workItems":[]}""");

        Assert.Empty(await stub.Client().GetWorkItemsAsync(new WorkItemQuery()));
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task MoreThanTwoHundredIdsAreCutIntoChunksTheEndpointWillAccept()
    {
        var ids = Enumerable.Range(1, 201).ToArray();
        var stub = new StubTransport()
            .Json(Wiql(ids))
            .Json(Batch([.. ids.Take(200).Select(id => Item(id, $"item {id}"))]))
            .Json(Batch(Item(201, "item 201")));

        var items = await stub.Client().GetWorkItemsAsync(new WorkItemQuery(), maxItems: 400);

        Assert.Equal(201, items.Count);
        // One query and two batches, not one batch of 201 - which the server answers with a 400.
        Assert.Equal(3, stub.Requests.Count);
        Assert.Equal(200, JsonDocument.Parse(stub.Bodies[1]).RootElement.GetProperty("ids").GetArrayLength());
        Assert.Equal(1, JsonDocument.Parse(stub.Bodies[2]).RootElement.GetProperty("ids").GetArrayLength());
    }

    [Fact]
    public async Task TheCeilingIsAppliedToTheIdsBeforeAnythingIsFetched()
    {
        var stub = new StubTransport()
            .Json(Wiql([.. Enumerable.Range(1, 500)]))
            .Json(Batch([.. Enumerable.Range(1, 3).Select(id => Item(id, $"item {id}"))]));

        await stub.Client().GetWorkItemsAsync(new WorkItemQuery(), maxItems: 3);

        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal(3, JsonDocument.Parse(stub.Bodies[1]).RootElement.GetProperty("ids").GetArrayLength());
    }

    [Fact]
    public async Task TheQuerysOrderIsReappliedBecauseTheBatchEndpointDoesNotKeepIt()
    {
        // WIQL orders by changed date; workitemsbatch answers in an order of its own choosing. A
        // list that trusts the second call shows the newest item somewhere in the middle.
        var stub = new StubTransport()
            .Json(Wiql(30, 10, 20))
            .Json(Batch(Item(10, "ten"), Item(20, "twenty"), Item(30, "thirty")));

        var items = await stub.Client().GetWorkItemsAsync(new WorkItemQuery());

        Assert.Equal([30, 10, 20], items.Select(i => i.Id));
    }

    [Fact]
    public async Task TheQueryGoesOutAsAPostWithTheWiqlInItsBody()
    {
        var stub = new StubTransport().Json("""{"workItems":[]}""");

        await stub.Client().QueryIdsAsync(new WorkItemQuery { Scope = WorkItemScope.Everyone });

        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://dev.azure.com/contoso/Fabrikam/_apis/wit/wiql?api-version=7.1",
            request.RequestUri!.ToString());
        Assert.Contains("FROM WorkItems", stub.Bodies[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARejectedTokenIsReportedAsATokenProblemAndNotAsBadJson()
    {
        // This is the failure this client was shaped around. An unauthenticated request to Azure
        // DevOps can come back 203 with the HTML of a sign-in page, so a client that checks only
        // IsSuccessStatusCode gets as far as the parser and then reports an unexpected character
        // at line 1 - which tells the person nothing about their expired token.
        var stub = new StubTransport().Respond(
            HttpStatusCode.NonAuthoritativeInformation,
            "<!DOCTYPE html><html><head><title>Sign In</title></head><body></body></html>",
            "text/html");

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Client().WhoAmIAsync());

        Assert.Contains("personal access token", error.Message, StringComparison.Ordinal);
        Assert.Contains("text/html", error.Message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NonAuthoritativeInformation, error.Status);
    }

    [Fact]
    public async Task TheServersOwnErrorTextIsPassedThroughUnchanged()
    {
        // Azure DevOps' messages carry a code and a specific cause. Replacing them with a message
        // of this program's own would throw away the only part worth reading.
        var stub = new StubTransport().Respond(HttpStatusCode.BadRequest,
            """{"$id":"1","message":"VS403474: You have exceeded the maximum number of work items.","typeKey":"QueryResultSizeLimitExceededException"}""");

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Client().QueryIdsAsync(new WorkItemQuery()));

        Assert.StartsWith("400: VS403474: You have exceeded the maximum number of work items.",
            error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnErrorWithNoMessageStillSaysWhatTheStatusMeant()
    {
        var stub = new StubTransport().Respond(HttpStatusCode.Forbidden, "{}");

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Client().QueryIdsAsync(new WorkItemQuery()));

        Assert.StartsWith("403: the token is valid but lacks the scope for this call.",
            error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheConnectionCheckReportsWhoTheTokenBelongsTo()
    {
        var stub = new StubTransport().Json(
            """{"authenticatedUser":{"id":"7f1b","providerDisplayName":"Dana Rivers"},"deploymentType":"hosted"}""");

        Assert.Equal("Dana Rivers", await stub.Client().WhoAmIAsync());
        Assert.Equal("https://dev.azure.com/contoso/_apis/connectionData?api-version=7.1",
            stub.Requests[0].RequestUri!.ToString());
    }

    /// <summary>
    /// The message in this payload is the server's, word for word, from a connection that failed
    /// against a real organization.
    /// </summary>
    private const string UnderPreview =
        """{"$id":"1","message":"The requested version \"7.1\" of the resource is under preview. The -preview flag must be supplied in the api-version for such requests. For example: \"7.1-preview\"","typeKey":"VssApiResourceNotFoundException"}""";

    [Fact]
    public async Task AResourceThatIsPreviewOnlyIsAskedForAgainWithThePreviewFlag()
    {
        var stub = new StubTransport()
            .Respond(HttpStatusCode.BadRequest, UnderPreview)
            .Json("""{"authenticatedUser":{"id":"7f1b","providerDisplayName":"Dana Rivers"},"deploymentType":"onPremises"}""");

        Assert.Equal("Dana Rivers", await stub.Client().WhoAmIAsync());

        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal("https://dev.azure.com/contoso/_apis/connectionData?api-version=7.1",
            stub.Requests[0].RequestUri!.ToString());
        Assert.Equal("https://dev.azure.com/contoso/_apis/connectionData?api-version=7.1-preview",
            stub.Requests[1].RequestUri!.ToString());
    }

    [Fact]
    public async Task TheRetryKeepsTheQueryStringAndThePostedBody()
    {
        var stub = new StubTransport()
            .Respond(HttpStatusCode.BadRequest, UnderPreview)
            .Json("""{"workItems":[{"id":17}]}""");

        Assert.Equal([17], await stub.Client().QueryIdsAsync(new WorkItemQuery()));

        // The second request has to be a whole request, not a bare URL: a POST whose body was
        // lost on the way through the retry would be answered with a different error entirely.
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal(stub.Bodies[0], stub.Bodies[1]);
        Assert.Contains("SELECT", stub.Bodies[1], StringComparison.Ordinal);
        Assert.EndsWith("wit/wiql?api-version=7.1-preview",
            stub.Requests[1].RequestUri!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AResourceKnownToBePreviewOnlyIsNotAskedTheReleasedVersionTwice()
    {
        var stub = new StubTransport()
            .Respond(HttpStatusCode.BadRequest, UnderPreview)
            .Json("""{"value":[{"name":"Bug"}]}""")
            .Json("""{"value":[{"name":"Bug"}]}""");

        var client = stub.Client();
        await client.ListTypesAsync();
        await client.ListTypesAsync();

        Assert.Equal(3, stub.Requests.Count);
        Assert.All(stub.Requests.Skip(1), request =>
            Assert.EndsWith("api-version=7.1-preview", request.RequestUri!.ToString(),
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnOrdinaryBadRequestIsNotRetried()
    {
        var stub = new StubTransport().Respond(HttpStatusCode.BadRequest,
            """{"message":"VS403474: You have exceeded the maximum number of work items."}""");

        await Assert.ThrowsAsync<TrackerException>(
            () => stub.Client().QueryIdsAsync(new WorkItemQuery()));

        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task ARedirectToSignInIsReportedAsTheTokenAndNotAsAnEmptyAnswer()
    {
        // Followed, this redirect ends at a sign-in page: 203 and HTML from a host nobody
        // configured. Unfollowed, it says what it is.
        var stub = new StubTransport().Redirect(
            "https://spsprodweu3.vssps.visualstudio.com/_signin?realm=dev.azure.com");

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Client().WhoAmIAsync());

        Assert.Contains("personal access token was not accepted", error.Message, StringComparison.Ordinal);
        Assert.Contains("different organization", error.Message, StringComparison.Ordinal);
        Assert.Contains("connectionData", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARedirectSomewhereElseBlamesTheConfiguredAddressInstead()
    {
        // A legacy {org}.visualstudio.com address redirects to dev.azure.com. That is a settings
        // problem, not a token problem, and saying "token" would send someone the wrong way.
        var stub = new StubTransport().Redirect("https://dev.azure.com/contoso/_apis/connectionData");

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Client().WhoAmIAsync());

        Assert.Contains("redirected the request to dev.azure.com", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("personal access token", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryErrorNamesTheResourceItCameFrom()
    {
        // The three errors that are not built by Explain had to be given the name separately,
        // and the content-type one is how this gap was found: it is the error a redirect used to
        // produce, and it said nothing about which call had failed.
        var html = new StubTransport().Respond(HttpStatusCode.NonAuthoritativeInformation,
            "<html>sign in</html>", "text/html");
        var htmlError = await Assert.ThrowsAsync<TrackerException>(() => html.Client().ListTypesAsync());
        Assert.Contains("(asking for wit/workitemtypes)", htmlError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnErrorNamesTheResourceItCameFrom()
    {
        // The API's own sentence often does not say which call refused - "the resource is under
        // preview" is the same words whichever resource it was - so the error has to add it.
        var stub = new StubTransport()
            .Respond(HttpStatusCode.BadRequest, UnderPreview)
            .Respond(HttpStatusCode.BadRequest, UnderPreview);

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Client().WhoAmIAsync());

        Assert.Contains("connectionData", error.Message, StringComparison.Ordinal);
    }
}
