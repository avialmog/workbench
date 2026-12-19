using System.Net;

namespace Workbench.Core.Tests;

/// <summary>
/// The pull request calls as they reach the transport: what is asked for, and what comes back.
/// </summary>
public class PullRequestRequestTests
{
    private const string TwoPullRequests = """
    {
      "count": 2,
      "value": [
        { "pullRequestId": 11, "title": "first", "status": "active",
          "repository": { "id": "r1", "name": "alpha" } },
        { "pullRequestId": 12, "title": "second", "status": "active",
          "repository": { "id": "r2", "name": "beta" } }
      ]
    }
    """;

    [Fact]
    public async Task TheSearchCriteriaReachTheAddress()
    {
        var stub = new StubTransport().Json(TwoPullRequests);

        await stub.Client().GetPullRequestsAsync(new PullRequestQuery
        {
            Scope = PullRequestScope.CreatedByMe,
            Status = PullRequestStatusFilter.Completed,
            IdentityId = "me-id",
        }, top: 100);

        var asked = stub.Requests[0].RequestUri!.ToString();

        Assert.Contains("/contoso/Fabrikam/_apis/git/pullrequests", asked, StringComparison.Ordinal);
        Assert.Contains("api-version=7.1", asked, StringComparison.Ordinal);
        Assert.Contains("searchCriteria.status=completed", asked, StringComparison.Ordinal);
        Assert.Contains("searchCriteria.creatorId=me-id", asked, StringComparison.Ordinal);
        Assert.Contains("%24top=100", asked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheListIsReadOutOfTheEnvelope()
    {
        var stub = new StubTransport().Json(TwoPullRequests);

        var prs = await stub.Client().GetPullRequestsAsync(new PullRequestQuery
        {
            Scope = PullRequestScope.Everyone,
        });

        Assert.Equal([11, 12], prs.Select(pr => pr.Id));
        Assert.Equal(["alpha", "beta"], prs.Select(pr => pr.RepositoryName));
    }

    [Fact]
    public async Task AndAlsoOutOfABareArray()
    {
        // The documentation declares this resource's 200 as an array and then shows an envelope
        // in its own sample. Rather than bet on which half is right, both are read - and this is
        // the half that no other resource in this client would have covered.
        var stub = new StubTransport().Json("""
        [ { "pullRequestId": 11, "title": "first", "status": "active" } ]
        """);

        var prs = await stub.Client().GetPullRequestsAsync(new PullRequestQuery
        {
            Scope = PullRequestScope.Everyone,
        });

        Assert.Equal(11, Assert.Single(prs).Id);
    }

    [Fact]
    public async Task AnAnswerWithNoListAtAllIsAnEmptyListRatherThanAThrow()
    {
        var stub = new StubTransport().Json("""{ "count": 0 }""");

        Assert.Empty(await stub.Client().GetPullRequestsAsync(new PullRequestQuery
        {
            Scope = PullRequestScope.Everyone,
        }));
    }

    [Fact]
    public async Task TheIdentityIsReadFromConnectionDataAndThenRemembered()
    {
        var stub = new StubTransport()
            .Json("""{ "authenticatedUser": { "id": "the-id", "providerDisplayName": "Dana Rivers" } }""");

        var client = stub.Client();

        Assert.Equal("the-id", await client.MyIdentityIdAsync());
        // Asked for once per run, not once per refresh - the stub would throw if it were asked
        // twice, since nothing is queued behind that first answer.
        Assert.Equal("the-id", await client.MyIdentityIdAsync());
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task AnIdentityTheServerWillNotNameIsAnEmptyStringRatherThanAnError()
    {
        // The scope that needs it then declines to send itself, which is a message on a panel
        // instead of a list that answers the wrong question.
        var stub = new StubTransport().Json("""{ "authenticatedUser": { } }""");

        Assert.Equal("", await stub.Client().MyIdentityIdAsync());
    }

    [Fact]
    public async Task DisabledRepositoriesAreNotOfferedAsFilters()
    {
        var stub = new StubTransport().Json("""
        {
          "value": [
            { "id": "r2", "name": "zeta" },
            { "id": "r1", "name": "alpha" },
            { "id": "r3", "name": "retired", "isDisabled": true },
            { "id": "r4", "name": "" }
          ]
        }
        """);

        var repositories = await stub.Client().ListRepositoriesAsync();

        // Sorted by name, since the filter list is read rather than ranked; the disabled one and
        // the nameless one are gone.
        Assert.Equal(["alpha", "zeta"], repositories.Select(repo => repo.Name));
    }

    [Fact]
    public async Task AFailureCarriesTheServersOwnWords()
    {
        // The Code scope is the one a token made for this program before the pull request tab
        // existed will be missing, so this is the error people will actually meet.
        var stub = new StubTransport().Respond(HttpStatusCode.Forbidden,
            """{ "message": "TF401027: You need the Git 'Read' permission to perform this action." }""");

        var error = await Assert.ThrowsAsync<TrackerException>(() =>
            stub.Client().GetPullRequestsAsync(new PullRequestQuery { Scope = PullRequestScope.Everyone }));

        Assert.Contains("TF401027", error.Message, StringComparison.Ordinal);
        Assert.Contains("git/pullrequests", error.Message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, error.Status);
    }
}
