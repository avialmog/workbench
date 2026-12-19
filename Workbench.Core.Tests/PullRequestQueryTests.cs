namespace Workbench.Core.Tests;

/// <summary>
/// The filters, as parameters. Unlike the work item query there is no grammar to get wrong here -
/// but there is a criterion that must never be silently dropped, which is what most of this is
/// about.
/// </summary>
public class PullRequestQueryTests
{
    private const string Me = "aa11bb22-cc33-4d44-9e55-66ff77889900";

    private static Dictionary<string, string> Parameters(PullRequestQuery query, int top = 50) =>
        query.ToParameters(top).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    [Fact]
    public void MyReviewQueueAsksForPullRequestsWhereIAmAReviewer()
    {
        var parameters = Parameters(new PullRequestQuery
        {
            Scope = PullRequestScope.AwaitingMyReview,
            IdentityId = Me,
        });

        Assert.Equal(Me, parameters["searchCriteria.reviewerId"]);
        Assert.False(parameters.ContainsKey("searchCriteria.creatorId"));
    }

    [Fact]
    public void MyOwnPullRequestsAskByCreatorInstead()
    {
        var parameters = Parameters(new PullRequestQuery
        {
            Scope = PullRequestScope.CreatedByMe,
            IdentityId = Me,
        });

        Assert.Equal(Me, parameters["searchCriteria.creatorId"]);
        Assert.False(parameters.ContainsKey("searchCriteria.reviewerId"));
    }

    [Fact]
    public void EveryonesPullRequestsNameNobody()
    {
        var parameters = Parameters(new PullRequestQuery
        {
            Scope = PullRequestScope.Everyone,
            // Even with an identity to hand, this scope must not narrow by it.
            IdentityId = Me,
        });

        Assert.False(parameters.ContainsKey("searchCriteria.reviewerId"));
        Assert.False(parameters.ContainsKey("searchCriteria.creatorId"));
    }

    [Fact]
    public void AScopeAboutAPersonIsNotReadyToSendWithoutOne()
    {
        // The point of the whole property. Sending "mine" with the identity criterion missing
        // returns the project's pull requests - a plausible-looking list that answers a question
        // nobody asked - so the caller is told not to send it rather than being left to notice.
        Assert.False(new PullRequestQuery { Scope = PullRequestScope.AwaitingMyReview }.IsReadyToSend);
        Assert.False(new PullRequestQuery { Scope = PullRequestScope.CreatedByMe }.IsReadyToSend);
        Assert.True(new PullRequestQuery { Scope = PullRequestScope.Everyone }.IsReadyToSend);

        Assert.True(new PullRequestQuery
        {
            Scope = PullRequestScope.AwaitingMyReview,
            IdentityId = Me,
        }.IsReadyToSend);
    }

    [Theory]
    [InlineData(PullRequestStatusFilter.Active, "active")]
    [InlineData(PullRequestStatusFilter.Completed, "completed")]
    [InlineData(PullRequestStatusFilter.Abandoned, "abandoned")]
    [InlineData(PullRequestStatusFilter.All, "all")]
    public void EachStatusIsSentAsTheWordTheApiDefines(PullRequestStatusFilter filter, string expected)
    {
        // The enum's names and the API's words are not the same thing, and "All" is the one that
        // would be wrong in the most expensive way: a status the server does not recognise is a
        // 400, not an unfiltered list.
        Assert.Equal(expected, Parameters(new PullRequestQuery { Status = filter })["searchCriteria.status"]);
    }

    [Fact]
    public void TheStatusIsAlwaysStatedRatherThanLeftToTheDefault()
    {
        // The API defaults to active when the criterion is absent, which happens to be this
        // program's default too - but relying on that would mean the request changes meaning if
        // either default ever moves.
        Assert.True(Parameters(new PullRequestQuery()).ContainsKey("searchCriteria.status"));
    }

    [Fact]
    public void OneRepositoryNarrowsTheSearchAndNoneLeavesItOut()
    {
        var all = Parameters(new PullRequestQuery());
        Assert.False(all.ContainsKey("searchCriteria.repositoryId"));

        var one = Parameters(new PullRequestQuery { RepositoryId = "9b1c2f44-0000-4a1e-9c3d-7f0e2d4a5b61" });
        Assert.Equal("9b1c2f44-0000-4a1e-9c3d-7f0e2d4a5b61", one["searchCriteria.repositoryId"]);
    }

    [Fact]
    public void HowManyToFetchIsSentAsTop()
    {
        Assert.Equal("200", Parameters(new PullRequestQuery(), 200)["$top"]);
    }

    [Fact]
    public void TheDescriptionIsTheRequestThatGoesOnTheWire()
    {
        // Shown under the filters, for the same reason the work item list shows its WIQL. It has
        // to be the real thing rather than a readable paraphrase, or it cannot be used to work
        // out why a list came back empty.
        var query = new PullRequestQuery
        {
            Scope = PullRequestScope.AwaitingMyReview,
            Status = PullRequestStatusFilter.All,
            RepositoryId = "repo-id",
            IdentityId = Me,
        };

        Assert.Equal(
            "git/pullrequests?searchCriteria.status=all&searchCriteria.repositoryId=repo-id" +
            $"&searchCriteria.reviewerId={Me}&$top=25",
            query.Describe(25));
    }
}
