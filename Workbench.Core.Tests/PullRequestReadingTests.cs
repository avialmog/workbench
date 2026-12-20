using System.Text.Json;

namespace Workbench.Core.Tests;

public class PullRequestReadingTests
{
    private static JsonElement Pr(string json) => JsonDocument.Parse(json).RootElement;

    /// <summary>
    /// Written from the published schema, with the fields the documentation's own sample leaves
    /// out - isDraft and closedDate - put in deliberately, since those are the two the sample
    /// gives no guidance on at all.
    /// </summary>
    private const string FullPullRequest = """
    {
      "pullRequestId": 742,
      "title": "Retry the resource as a preview when the server asks for it",
      "status": "active",
      "creationDate": "2026-12-14T08:11:02.4Z",
      "sourceRefName": "refs/heads/feature/preview-retry",
      "targetRefName": "refs/heads/main",
      "isDraft": false,
      "mergeStatus": "succeeded",
      "repository": { "id": "9b1c2f44-0000-4a1e-9c3d-7f0e2d4a5b61", "name": "workbench" },
      "createdBy": { "id": "aa11bb22-cc33-4d44-9e55-66ff77889900", "displayName": "Dana Rivers" },
      "reviewers": [
        { "id": "aa11bb22-cc33-4d44-9e55-66ff77889900", "displayName": "Dana Rivers", "vote": 0 },
        { "id": "bb22cc33-dd44-4e55-9f66-77aa88bb9900", "displayName": "Sam Okafor", "vote": 10, "isRequired": true },
        { "id": "cc33dd44-ee55-4f66-9a77-88bb99cc0011", "displayName": "Lee Ndlovu", "vote": -5 }
      ]
    }
    """;

    [Fact]
    public void APullRequestIsFlattenedIntoWhatTheListShows()
    {
        var pr = AzureDevOpsClient.ReadPullRequest(Pr(FullPullRequest));

        Assert.Equal(742, pr.Id);
        Assert.Equal("Retry the resource as a preview when the server asks for it", pr.Title);
        Assert.Equal(PullRequestState.Active, pr.State);
        Assert.Equal("workbench", pr.RepositoryName);
        Assert.Equal("Dana Rivers", pr.CreatedBy);
        Assert.Equal("feature/preview-retry", pr.SourceBranch);
        Assert.Equal("main", pr.TargetBranch);
        Assert.Equal("feature/preview-retry → main", pr.Direction);
        Assert.False(pr.IsDraft);
        Assert.False(pr.HasConflicts);
        Assert.Equal(3, pr.Reviewers.Count);
    }

    [Fact]
    public void TheFullRefIsKeptBesideTheShortenedOne()
    {
        // The short name is what a person reads; the ref is what identifies the branch. A model
        // that kept only the short name could not tell refs/heads/main from refs/tags/main.
        var pr = AzureDevOpsClient.ReadPullRequest(Pr(FullPullRequest));

        Assert.Equal("refs/heads/feature/preview-retry", pr.SourceRef);
        Assert.Equal("refs/heads/main", pr.TargetRef);
    }

    [Theory]
    [InlineData("active", PullRequestState.Active)]
    [InlineData("completed", PullRequestState.Completed)]
    [InlineData("abandoned", PullRequestState.Abandoned)]
    [InlineData("notSet", PullRequestState.NotSet)]
    // Case is not promised by the API, which has spelt enum values both ways across resources.
    [InlineData("ACTIVE", PullRequestState.Active)]
    [InlineData("somethingNew", PullRequestState.Unknown)]
    [InlineData("", PullRequestState.Unknown)]
    [InlineData(null, PullRequestState.Unknown)]
    public void TheStatusWordBecomesTheState(string? status, PullRequestState expected)
    {
        Assert.Equal(expected, PullRequest.ReadState(status));
    }

    [Fact]
    public void AnUnknownStateKeepsTheWordTheServerUsed()
    {
        // Same reasoning as the pipeline outcomes: the enum cannot grow a case for a status that
        // did not exist when this was written, so the original survives and can be shown.
        var pr = AzureDevOpsClient.ReadPullRequest(
            Pr("""{ "pullRequestId": 1, "title": "x", "status": "somethingNew" }"""));

        Assert.Equal(PullRequestState.Unknown, pr.State);
        Assert.Equal("somethingNew", pr.RawStatus);
    }

    [Theory]
    [InlineData(10, ReviewerVote.Approved)]
    [InlineData(5, ReviewerVote.ApprovedWithSuggestions)]
    [InlineData(0, ReviewerVote.NoVote)]
    [InlineData(-5, ReviewerVote.WaitingForAuthor)]
    [InlineData(-10, ReviewerVote.Rejected)]
    // The field is an int16, so a value outside the five documented ones is possible. The sign
    // is what the API's numbering encodes, and it is what gets trusted.
    [InlineData(7, ReviewerVote.ApprovedWithSuggestions)]
    [InlineData(20, ReviewerVote.Approved)]
    [InlineData(-1, ReviewerVote.WaitingForAuthor)]
    [InlineData(-100, ReviewerVote.Rejected)]
    public void AVoteBecomesAVerdict(int vote, ReviewerVote expected)
    {
        var reviewer = new PullRequestReviewer { Id = "x", DisplayName = "x", Vote = vote };

        Assert.Equal(expected, reviewer.Verdict);
        Assert.Equal(vote > 0, reviewer.IsApproval);
        Assert.Equal(vote < 0, reviewer.IsBlocking);
    }

    [Fact]
    public void ApprovalsAndRejectionsAreCountedSeparately()
    {
        var pr = AzureDevOpsClient.ReadPullRequest(Pr(FullPullRequest));

        Assert.Equal(1, pr.Approvals);
        Assert.Equal(1, pr.Rejections);
        // -5 is "waiting for author", which is not a rejection.
        Assert.False(pr.IsRejected);
        Assert.True(pr.IsWaitingForAuthor);
    }

    [Fact]
    public void ARejectionOutranksAWaitingVote()
    {
        // Both are blocking and only one line is shown, so the order has to be settled: a
        // rejection is the more serious of the two and a row that said "waiting for author"
        // while someone had rejected it would be misleading.
        var pr = AzureDevOpsClient.ReadPullRequest(Pr("""
        {
          "pullRequestId": 5, "title": "x", "status": "active",
          "reviewers": [
            { "id": "a", "displayName": "A", "vote": -5 },
            { "id": "b", "displayName": "B", "vote": -10 }
          ]
        }
        """));

        Assert.True(pr.IsRejected);
        Assert.False(pr.IsWaitingForAuthor);
    }

    [Fact]
    public void AReviewerIsOptionalUnlessTheServerSaysOtherwise()
    {
        // isRequired is absent rather than false when a reviewer is optional, so the absence has
        // to read as "optional" - the other way round would mark every reviewer as required on
        // any server that omits the field.
        var pr = AzureDevOpsClient.ReadPullRequest(Pr(FullPullRequest));

        Assert.False(pr.Reviewers[0].IsRequired);
        Assert.True(pr.Reviewers[1].IsRequired);
    }

    [Fact]
    public void ADraftIsOnlyADraftWhenTheServerSaysSo()
    {
        var absent = AzureDevOpsClient.ReadPullRequest(
            Pr("""{ "pullRequestId": 1, "title": "x", "status": "active" }"""));
        var stated = AzureDevOpsClient.ReadPullRequest(
            Pr("""{ "pullRequestId": 1, "title": "x", "status": "active", "isDraft": true }"""));

        Assert.False(absent.IsDraft);
        Assert.True(stated.IsDraft);
    }

    [Fact]
    public void ConflictsAreReadFromTheMergeStatus()
    {
        var conflicted = AzureDevOpsClient.ReadPullRequest(Pr("""
        { "pullRequestId": 1, "title": "x", "status": "active", "mergeStatus": "conflicts" }
        """));

        Assert.True(conflicted.HasConflicts);
        Assert.Equal("conflicts", conflicted.MergeStatus);

        // Every other value is kept and shown rather than acted on.
        foreach (var other in new[] { "succeeded", "queued", "notSet", "rejectedByPolicy", "failure", "" })
        {
            var pr = AzureDevOpsClient.ReadPullRequest(Pr($$"""
            { "pullRequestId": 1, "title": "x", "status": "active", "mergeStatus": "{{other}}" }
            """));
            Assert.False(pr.HasConflicts);
        }
    }

    [Fact]
    public void APullRequestWithNothingOptionalInItStillReads()
    {
        // The leanest payload the schema permits. Every absent field has to have an answer, or
        // the first project without reviewers takes the window down.
        var pr = AzureDevOpsClient.ReadPullRequest(Pr("""{ "pullRequestId": 9 }"""));

        Assert.Equal(9, pr.Id);
        Assert.Equal("", pr.Title);
        Assert.Equal("", pr.RepositoryName);
        Assert.Equal("", pr.CreatedBy);
        Assert.Empty(pr.Reviewers);
        Assert.Null(pr.CreatedAt);
        Assert.Null(pr.ClosedAt);
        Assert.Null(pr.Age(DateTimeOffset.UtcNow));
        Assert.Equal(PullRequestState.Unknown, pr.State);
    }

    // ---- waiting on me ------------------------------------------------------------------------

    private const string MyId = "bb22cc33-dd44-4e55-9f66-77aa88bb9900";

    [Fact]
    public void ReviewerLookupIsByIdAndIgnoresCase()
    {
        var pr = AzureDevOpsClient.ReadPullRequest(Pr(FullPullRequest));

        Assert.Equal("Sam Okafor", pr.ReviewerById(MyId)!.DisplayName);
        Assert.Equal("Sam Okafor", pr.ReviewerById(MyId.ToUpperInvariant())!.DisplayName);
        Assert.Null(pr.ReviewerById("nobody"));
        // An empty id must not match the first reviewer with an empty one.
        Assert.Null(pr.ReviewerById(""));
    }

    [Fact]
    public void APullRequestWaitsForSomeoneOnlyWhileTheyHaveNotVoted()
    {
        var pr = AzureDevOpsClient.ReadPullRequest(Pr(FullPullRequest));

        // Sam has approved it, so it is not waiting for Sam.
        Assert.False(pr.AwaitsVoteFrom(MyId));
        // Lee has voted "waiting for author", which is a vote.
        Assert.False(pr.AwaitsVoteFrom("cc33dd44-ee55-4f66-9a77-88bb99cc0011"));
        // Someone who is not on it at all is not being waited on either.
        Assert.False(pr.AwaitsVoteFrom("someone-else"));
    }

    [Fact]
    public void ThePullRequestYouOpenedIsNotWaitingForYourOwnVote()
    {
        // This is the one that would quietly inflate the badge. Azure DevOps puts the author in
        // the reviewers list with vote 0, so without the author check every pull request a
        // person opens counts as work waiting for them.
        var pr = AzureDevOpsClient.ReadPullRequest(Pr(FullPullRequest));
        var dana = "aa11bb22-cc33-4d44-9e55-66ff77889900";

        Assert.Equal(0, pr.ReviewerById(dana)!.Vote);
        Assert.Equal(dana, pr.CreatedById);
        Assert.False(pr.AwaitsVoteFrom(dana));
    }

    [Fact]
    public void ADraftIsNotWaitingForAnybody()
    {
        var pr = AzureDevOpsClient.ReadPullRequest(Pr("""
        {
          "pullRequestId": 1, "title": "x", "status": "active", "isDraft": true,
          "createdBy": { "id": "author", "displayName": "A" },
          "reviewers": [ { "id": "me", "displayName": "Me", "vote": 0 } ]
        }
        """));

        Assert.False(pr.AwaitsVoteFrom("me"));
    }

    [Fact]
    public void NorIsOneThatHasAlreadyBeenCompleted()
    {
        var pr = AzureDevOpsClient.ReadPullRequest(Pr("""
        {
          "pullRequestId": 1, "title": "x", "status": "completed",
          "createdBy": { "id": "author", "displayName": "A" },
          "reviewers": [ { "id": "me", "displayName": "Me", "vote": 0 } ]
        }
        """));

        Assert.False(pr.AwaitsVoteFrom("me"));
    }

    [Fact]
    public void AnOpenPullRequestFromSomeoneElseWithNoVoteFromMeIsWaitingForMe()
    {
        var pr = AzureDevOpsClient.ReadPullRequest(Pr("""
        {
          "pullRequestId": 1, "title": "x", "status": "active",
          "createdBy": { "id": "author", "displayName": "A" },
          "reviewers": [ { "id": "me", "displayName": "Me", "vote": 0 } ]
        }
        """));

        Assert.True(pr.AwaitsVoteFrom("me"));
    }

    // ---- age ----------------------------------------------------------------------------------

    [Fact]
    public void AnOpenPullRequestIsAgedAgainstNowAndAClosedOneAgainstItsClosingDate()
    {
        var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

        var open = AzureDevOpsClient.ReadPullRequest(Pr("""
        { "pullRequestId": 1, "title": "x", "status": "active",
          "creationDate": "2026-12-14T12:00:00Z" }
        """));
        Assert.Equal(5, open.Age(now)!.Value.TotalDays, 3);

        // A completed pull request stops ageing. One closed last year should not read as a year
        // old and counting.
        var closed = AzureDevOpsClient.ReadPullRequest(Pr("""
        { "pullRequestId": 1, "title": "x", "status": "completed",
          "creationDate": "2026-12-14T12:00:00Z", "closedDate": "2026-12-16T12:00:00Z" }
        """));
        Assert.Equal(2, closed.Age(now)!.Value.TotalDays, 3);
    }

    // ---- the web address ------------------------------------------------------------------------

    [Fact]
    public void ThePullRequestPageIsBuiltFromTheRepositoryNameAndNotItsId()
    {
        // The API takes the id and the web interface takes the name. Linking with the wrong one
        // produces a URL that looks right and 404s.
        var pr = AzureDevOpsClient.ReadPullRequest(Pr(FullPullRequest));
        var page = new Connection("contoso", "Fabrikam").PullRequestPage(pr.RepositoryName, pr.Id);

        Assert.Equal("https://dev.azure.com/contoso/Fabrikam/_git/workbench/pullrequest/742",
            page.ToString());
        Assert.DoesNotContain(pr.RepositoryId, page.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ARepositoryNameWithASpaceInItStaysEscapedInWhatTheBrowserIsGiven()
    {
        // Azure DevOps allows spaces in a repository name, so this is a real address and not a
        // contrived one. The assertion is on AbsoluteUri rather than ToString because those two
        // differ here and only one of them is used: ToString unescapes the URL for display, while
        // AbsoluteUri keeps the escaping - and AbsoluteUri is what Browser.Open hands to the
        // shell. Asserting on ToString would have passed while proving nothing about the part
        // that matters.
        var page = new Connection("contoso", "Fabrikam").PullRequestPage("web front end", 12);

        Assert.Equal("https://dev.azure.com/contoso/Fabrikam/_git/web%20front%20end/pullrequest/12",
            page.AbsoluteUri);
    }
}
