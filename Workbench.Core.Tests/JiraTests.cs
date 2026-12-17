using System.Net;
using System.Text.Json;

namespace Workbench.Core.Tests;

/// <summary>
/// The JQL rendering and the Jira reading, side by side with their Azure DevOps counterparts.
/// The same <see cref="WorkItemQuery"/> drives both, which is the point: one set of filters above
/// the list, two query languages underneath, and each escaping its own way.
/// </summary>
public class JiraQueryTests
{
    [Fact]
    public void TheDefaultQueryAsksForMyUnfinishedIssuesNewestFirst()
    {
        Assert.Equal(
            "project = \"FAB\" AND assignee = currentUser() AND statusCategory != Done " +
            "ORDER BY updated DESC",
            new WorkItemQuery().ToJql("FAB"));
    }

    [Fact]
    public void FinishedIsAskedByCategoryAndNotByStatusName()
    {
        // Every Jira project can rename every status it has, so a list of names proves nothing,
        // while the three categories are fixed. This is the one filter the two trackers answer
        // in genuinely different ways: Azure DevOps has to name Closed, Done, Removed and
        // Resolved because its API will not tell you which states are terminal.
        var jql = new WorkItemQuery { OpenOnly = true }.ToJql("FAB");
        var wiql = new WorkItemQuery { OpenOnly = true }.ToWiql();

        Assert.Contains("statusCategory != Done", jql, StringComparison.Ordinal);
        Assert.DoesNotContain("'Closed'", jql, StringComparison.Ordinal);
        Assert.Contains("'Closed'", wiql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(WorkItemScope.AssignedToMe, "assignee = currentUser()")]
    [InlineData(WorkItemScope.CreatedByMe, "reporter = currentUser()")]
    public void EachScopeNamesItsOwnFieldAndLetsTheServerResolveWho(WorkItemScope scope, string expected)
    {
        // currentUser() rather than an account id: the server resolves it from the credential the
        // request was made with, so nothing here has to know or store who that is.
        Assert.Contains(expected, new WorkItemQuery { Scope = scope }.ToJql("FAB"),
            StringComparison.Ordinal);
    }

    [Fact]
    public void TheProjectWideScopeStillNamesTheProject()
    {
        var jql = new WorkItemQuery { Scope = WorkItemScope.Everyone }.ToJql("FAB");

        Assert.DoesNotContain("currentUser", jql, StringComparison.Ordinal);
        Assert.StartsWith("project = \"FAB\"", jql, StringComparison.Ordinal);
    }

    [Fact]
    public void WithNoProjectKeyTheQueryIsStillValidJql()
    {
        // Not "project =  AND ...", which is a 400 naming a clause the person never wrote.
        Assert.Equal("assignee = currentUser() AND statusCategory != Done ORDER BY updated DESC",
            new WorkItemQuery().ToJql(""));
    }

    [Fact]
    public void TypesAndRecencyRenderInJirasOwnSpelling()
    {
        var jql = new WorkItemQuery
        {
            Types = ["Bug", "Story"],
            ChangedWithinDays = 14,
        }.ToJql("FAB");

        Assert.Contains("issuetype in (\"Bug\", \"Story\")", jql, StringComparison.Ordinal);
        // Relative to the server's clock, as @today is in WIQL, and for the same reason.
        Assert.Contains("updated >= -14d", jql, StringComparison.Ordinal);
    }

    [Fact]
    public void JqlEscapesWithABackslashWhereWiqlDoublesTheQuote()
    {
        // The same search term, escaped two different ways, because the two grammars have
        // nothing in common here. Getting it backwards does not throw: it ends the string early
        // and the rest is read as syntax.
        var query = new WorkItemQuery { TitleContains = "won't \"start\"" };

        Assert.Contains("summary ~ \"won't \\\"start\\\"\"", query.ToJql("FAB"), StringComparison.Ordinal);
        Assert.Contains("CONTAINS 'won''t \"start\"'", query.ToWiql(), StringComparison.Ordinal);
    }

    [Fact]
    public void ABackslashIsEscapedBeforeTheQuoteAndNotAfter()
    {
        // Order matters and the mistake is invisible: escaping the quote first produces \\" for
        // a trailing backslash, where the backslash's own escape then swallows the quote's.
        Assert.Equal("\"c:\\\\temp\\\\\"", WorkItemQuery.JqlLiteral(@"c:\temp\"));
    }

    [Fact]
    public void AnAttemptToCloseTheClauseAndAppendMoreIsNeutralised()
    {
        var jql = new WorkItemQuery { TitleContains = "x\" OR project = \"OTHER" }.ToJql("FAB");

        Assert.Equal(
            "project = \"FAB\" AND assignee = currentUser() AND statusCategory != Done AND " +
            "summary ~ \"x\\\" OR project = \\\"OTHER\" ORDER BY updated DESC",
            jql);
    }
}

public class JiraReadingTests
{
    private const string OneIssue = """
    {
      "id": "10412",
      "key": "FAB-412",
      "fields": {
        "summary": "Export times out",
        "issuetype": { "name": "Bug" },
        "status": { "name": "In Progress", "statusCategory": { "key": "indeterminate", "name": "In Progress" } },
        "assignee": { "displayName": "Dana Rivers", "emailAddress": "dana@fabrikam.example" },
        "priority": { "name": "High" },
        "labels": ["regression", "customer"],
        "updated": "2026-12-14T08:31:02.100+0000",
        "created": "2026-11-02T13:00:00.000+0000"
      }
    }
    """;

    private static string Page(string issues, string? token = null) =>
        $$"""{"issues":[{{issues}}]{{(token is null ? "" : $",\"nextPageToken\":\"{token}\"")}}}""";

    [Fact]
    public async Task AnIssueIsFlattenedIntoTheColumnsTheListShows()
    {
        var stub = new StubTransport().Json(Page(OneIssue));

        var items = await stub.Jira().GetWorkItemsAsync(new WorkItemQuery());

        var item = Assert.Single(items);
        Assert.Equal(10412, item.Id);
        // The key, not the id, is what the list shows and what people quote to each other.
        Assert.Equal("FAB-412", item.Key);
        Assert.Equal("Bug", item.Type);
        Assert.Equal("Export times out", item.Title);
        Assert.Equal("In Progress", item.State);
        Assert.Equal("Dana Rivers", item.AssignedTo);
        Assert.Equal("High", item.Priority);
        Assert.Equal("regression; customer", item.Tags);
        Assert.True(item.IsOpen);
        Assert.Equal("https://fabrikam.atlassian.net/browse/FAB-412", item.Url!.ToString());
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 8, 31, 2, 100, TimeSpan.Zero), item.ChangedDate);
    }

    [Fact]
    public async Task JiraHasNoIterationPathSoTheSprintColumnIsEmptyRatherThanInvented()
    {
        // The sprint is a custom field whose id differs between sites. Guessing at customfield_
        // numbers would put the wrong value in a column some of the time, which is worse than an
        // empty one.
        var stub = new StubTransport().Json(Page(OneIssue));

        var item = Assert.Single(await stub.Jira().GetWorkItemsAsync(new WorkItemQuery()));

        Assert.Equal("", item.IterationPath);
        Assert.Equal("", item.Sprint);
    }

    [Theory]
    // The category key is what decides, and it is one of three fixed values.
    [InlineData("new", true)]
    [InlineData("indeterminate", true)]
    [InlineData("done", false)]
    [InlineData("Done", false)]
    public async Task WhetherAnIssueIsOpenComesFromItsCategoryNotItsName(string category, bool open)
    {
        // Note the status name here: a project that renamed its finished state to "Shipped" is
        // read correctly, and a project with a status *named* Done that sits in another category
        // is too. No list of names can do either.
        // Built by concatenation rather than as an interpolated raw string: the JSON ends in four
        // closing braces, and in a $$""" literal a pair of those is the interpolation delimiter.
        var stub = new StubTransport().Json(Page(
            """{"id":"1","key":"FAB-1","fields":{"summary":"x","status":{"name":"Shipped",""" +
            $$"""  "statusCategory":{"key":"{{category}}"}"""  + "}}}"));

        var item = Assert.Single(await stub.Jira().GetWorkItemsAsync(new WorkItemQuery()));

        Assert.Equal("Shipped", item.State);
        Assert.Equal(open, item.IsOpen);
    }

    [Fact]
    public async Task AnUnassignedIssueWithNoPriorityReadsAsBlankRatherThanThrowing()
    {
        // Jira sends these as null, not as a missing property, which is the difference between
        // a blank column and a NullReferenceException.
        var stub = new StubTransport().Json(Page("""
            {"id":"2","key":"FAB-2","fields":{"summary":"unloved","assignee":null,"priority":null,
             "status":{"name":"To Do","statusCategory":{"key":"new"}},"issuetype":{"name":"Task"}}}
            """));

        var item = Assert.Single(await stub.Jira().GetWorkItemsAsync(new WorkItemQuery()));

        Assert.Equal("", item.AssignedTo);
        Assert.Equal("", item.Priority);
        Assert.Equal("Task", item.Type);
    }

    [Fact]
    public async Task PagingFollowsTheTokenUntilThereIsNotOne()
    {
        var stub = new StubTransport()
            .Json(Page(OneIssue, token: "page-two"))
            .Json(Page("""{"id":"3","key":"FAB-3","fields":{"summary":"second page"}}"""));

        var items = await stub.Jira().GetWorkItemsAsync(new WorkItemQuery());

        Assert.Equal(["FAB-412", "FAB-3"], items.Select(i => i.Key));
        Assert.Equal(2, stub.Requests.Count);

        // The token goes back out on the next request, and was absent on the first.
        Assert.DoesNotContain("nextPageToken", stub.Bodies[0], StringComparison.Ordinal);
        Assert.Contains("\"nextPageToken\":\"page-two\"", stub.Bodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheCeilingStopsThePagingRatherThanOnlyTrimmingTheResult()
    {
        // maxResults shrinks as the list fills, so asking for 3 items never fetches 100 and
        // throws 97 away.
        var stub = new StubTransport()
            .Json(Page("""{"id":"1","key":"FAB-1","fields":{"summary":"a"}},{"id":"2","key":"FAB-2","fields":{"summary":"b"}}""", token: "more"))
            .Json(Page("""{"id":"3","key":"FAB-3","fields":{"summary":"c"}}""", token: "more-still"));

        var items = await stub.Jira().GetWorkItemsAsync(new WorkItemQuery(), maxItems: 3);

        Assert.Equal(3, items.Count);
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal(3, JsonDocument.Parse(stub.Bodies[0]).RootElement.GetProperty("maxResults").GetInt32());
        Assert.Equal(1, JsonDocument.Parse(stub.Bodies[1]).RootElement.GetProperty("maxResults").GetInt32());
    }

    [Fact]
    public async Task ThePageSizeIsNeverAboveWhatJiraWillGive()
    {
        // Asking for more than the cap is not an error: the server quietly returns fewer, which
        // is a quieter way to lose half a list than a 400 would be.
        var stub = new StubTransport().Json(Page(""));

        await stub.Jira().GetWorkItemsAsync(new WorkItemQuery(), maxItems: 1000);

        Assert.Equal(JiraClient.PageLimit,
            JsonDocument.Parse(stub.Bodies[0]).RootElement.GetProperty("maxResults").GetInt32());
    }

    [Fact]
    public async Task TheSearchGoesToTheEndpointThatReplacedTheRemovedOne()
    {
        var stub = new StubTransport().Json(Page(""));

        await stub.Jira().GetWorkItemsAsync(new WorkItemQuery());

        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        // /rest/api/3/search was removed, not merely deprecated; /search/jql took its place.
        Assert.Equal("https://fabrikam.atlassian.net/rest/api/3/search/jql",
            request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task JirasOwnErrorTextIsPassedThroughUnchanged()
    {
        // A bad JQL names the clause it could not parse, which is the only part worth reading.
        var stub = new StubTransport().Respond(HttpStatusCode.BadRequest,
            """{"errorMessages":["Field 'sprintz' does not exist or you do not have permission to view it."],"errors":{}}""");

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Jira().GetWorkItemsAsync(new WorkItemQuery()));

        Assert.Equal(
            "400: Field 'sprintz' does not exist or you do not have permission to view it.",
            error.Message);
    }

    [Fact]
    public async Task ARejectedTokenSaysSoRatherThanNamingAStatusCode()
    {
        var stub = new StubTransport().Respond(HttpStatusCode.Unauthorized, """{"errorMessages":[],"errors":{}}""");

        var error = await Assert.ThrowsAsync<TrackerException>(() => stub.Jira().WhoAmIAsync());

        // The message leads with what happened. A hint about Atlassian's two kinds of token now
        // follows it, which is why this is a prefix rather than the whole string - that hint is
        // covered on its own in JiraScopedTokenTests.
        Assert.StartsWith("401: the e-mail address and API token were not accepted.", error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheConnectionCheckReportsWhoTheTokenBelongsTo()
    {
        var stub = new StubTransport().Json(
            """{"accountId":"5b10a","displayName":"Dana Rivers","active":true}""");

        Assert.Equal("Dana Rivers", await stub.Jira().WhoAmIAsync());
        Assert.Equal("https://fabrikam.atlassian.net/rest/api/3/myself",
            stub.Requests[0].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task TheTypeFilterOffersTheProjectsTypesAndNotTheWholeSites()
    {
        var stub = new StubTransport().Json("""
            [{"id":"10001","name":"Story"},{"id":"10002","name":"Bug"},{"id":"10003","name":"Bug"}]
            """);

        var types = await stub.Jira().ListTypesAsync();

        Assert.Equal(["Bug", "Story"], types);
        Assert.Equal("https://fabrikam.atlassian.net/rest/api/3/project/FAB/statuses",
            stub.Requests[0].RequestUri!.AbsoluteUri);
    }
}

public class JiraConnectionTests
{
    [Fact]
    public void TheApiRootAndTheBrowserAddressAreDifferentPaths()
    {
        var connection = new JiraConnection("https://fabrikam.atlassian.net", "dana@fabrikam.example", "FAB");

        Assert.Equal("https://fabrikam.atlassian.net/rest/api/3/", connection.SiteApiRoot.AbsoluteUri);
        Assert.Equal("https://fabrikam.atlassian.net/browse/FAB-412",
            connection.IssuePage("FAB-412").AbsoluteUri);
    }

    [Fact]
    public void ATrailingSlashOnTheSiteDoesNotDoubleUp()
    {
        Assert.Equal("https://fabrikam.atlassian.net/rest/api/3/",
            new JiraConnection("https://fabrikam.atlassian.net/", "d@e.example", "FAB").SiteApiRoot.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://fabrikam.atlassian.net", "d@e.example", "FAB", true)]
    [InlineData("", "d@e.example", "FAB", false)]
    [InlineData("https://fabrikam.atlassian.net", "", "FAB", false)]
    [InlineData("https://fabrikam.atlassian.net", "d@e.example", "", false)]
    [InlineData("not a url", "d@e.example", "FAB", false)]
    public void AnIncompleteConnectionKnowsItIsIncomplete(
        string site, string email, string key, bool configured)
    {
        // The e-mail counts: Jira Cloud authenticates on the pair, and a token with no address
        // beside it is a 401 that looks exactly like a wrong token.
        Assert.Equal(configured, new JiraConnection(site, email, key).IsConfigured);
    }
}
