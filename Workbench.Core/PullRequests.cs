namespace Workbench.Core;

/// <summary>
/// What state a pull request is in, as the API's <c>status</c> field reports it.
///
/// <see cref="NotSet"/> is the API's own default value and not an error; <see cref="Unknown"/> is
/// this program failing to recognise a word, which is a different thing and is shown as the
/// server's own text rather than guessed at.
/// </summary>
public enum PullRequestState
{
    NotSet,
    Active,
    Completed,
    Abandoned,
    Unknown,
}

/// <summary>
/// A reviewer's vote. The numbers are the API's, not this program's: Azure DevOps defines the
/// vote as 10 approved, 5 approved with suggestions, 0 no vote, -5 waiting for author, -10
/// rejected. They are written out here so the sign carries its meaning - anything above zero
/// moves a pull request along and anything below it holds the pull request up.
/// </summary>
public enum ReviewerVote
{
    Rejected = -10,
    WaitingForAuthor = -5,
    NoVote = 0,
    ApprovedWithSuggestions = 5,
    Approved = 10,
}

/// <summary>One person on a pull request, and what they have said about it.</summary>
public sealed record PullRequestReviewer
{
    /// <summary>
    /// The identity id. Kept because it is the only dependable way to find yourself in this
    /// list - display names are not unique and the e-mail address is a deprecated field.
    /// </summary>
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    /// <summary>
    /// The vote as the number the API sent. Held raw rather than as the enum alone, because the
    /// field is an int16 and a value outside the five documented ones should still be readable
    /// rather than rounded into a verdict nobody cast.
    /// </summary>
    public required int Vote { get; init; }

    /// <summary>
    /// Whether the pull request cannot complete without this person. Absent from the payload
    /// unless it is true, which reads as optional - the right way round.
    /// </summary>
    public bool IsRequired { get; init; }

    /// <summary>Whether they have declined to review it at all.</summary>
    public bool HasDeclined { get; init; }

    /// <summary>
    /// The vote as a verdict. The bands are wider than the five documented numbers on purpose:
    /// the field is an int16, and an undocumented 7 is far more likely to mean "some kind of
    /// approval" than to mean nothing at all. The sign is what is trusted, since that is what
    /// the API's own numbering encodes.
    /// </summary>
    public ReviewerVote Verdict => Vote switch
    {
        >= 10 => ReviewerVote.Approved,
        >= 1 => ReviewerVote.ApprovedWithSuggestions,
        0 => ReviewerVote.NoVote,
        >= -9 => ReviewerVote.WaitingForAuthor,
        _ => ReviewerVote.Rejected,
    };

    public bool IsApproval => Vote > 0;

    public bool IsBlocking => Vote < 0;
}

/// <summary>
/// One pull request, flattened into what the list shows.
///
/// The branches are kept as the API gave them as well as shortened, because the full ref is what
/// identifies the branch and the short name is only what a person reads. The same goes for the
/// status: the word the server used survives alongside the enum, so a state this program has
/// never seen can still be shown rather than becoming a blank cell.
/// </summary>
public sealed record PullRequest
{
    /// <summary>
    /// The pull request number - what people quote to each other and what the web address takes.
    /// This is <c>pullRequestId</c>, which is unique across the organization rather than per
    /// repository.
    /// </summary>
    public required int Id { get; init; }

    public required string Title { get; init; }

    /// <summary>
    /// The repository's name, which is what the web address of the pull request is built from -
    /// so a list of pull requests cannot be linked without it.
    /// </summary>
    public required string RepositoryName { get; init; }

    /// <summary>The repository's id, which is what the search criteria take.</summary>
    public string RepositoryId { get; init; } = "";

    public required PullRequestState State { get; init; }

    /// <summary>The server's own word for the state, kept for the states not recognised above.</summary>
    public string RawStatus { get; init; } = "";

    public string CreatedBy { get; init; } = "";

    /// <summary>
    /// The author's identity id. Needed for a reason that is not obvious: Azure DevOps puts the
    /// author in the reviewers list with no vote, so "pull requests waiting for my vote" counts
    /// every pull request I opened myself unless the author is excluded by id.
    /// </summary>
    public string CreatedById { get; init; } = "";

    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>When it was completed, abandoned, or merged elsewhere. Absent while it is open.</summary>
    public DateTimeOffset? ClosedAt { get; init; }

    public string SourceRef { get; init; } = "";
    public string TargetRef { get; init; } = "";

    /// <summary>
    /// A draft, or work in progress. Absent from the payload unless true, so an older server
    /// that does not send it at all reads as "not a draft" rather than as a mystery.
    /// </summary>
    public bool IsDraft { get; init; }

    /// <summary>
    /// Whether the merge can be computed: the API's <c>mergeStatus</c>, one of notSet, queued,
    /// conflicts, succeeded, rejectedByPolicy or failure. Kept as text because the only value
    /// this list acts on is "conflicts" and the rest are better shown than translated.
    /// </summary>
    public string MergeStatus { get; init; } = "";

    public IReadOnlyList<PullRequestReviewer> Reviewers { get; init; } = [];

    public string SourceBranch => GitRef.Shorten(SourceRef);

    public string TargetBranch => GitRef.Shorten(TargetRef);

    /// <summary>"feature/retry-policy into main", which is the one line that says what this is.</summary>
    public string Direction => $"{SourceBranch} → {TargetBranch}";

    public bool HasConflicts =>
        MergeStatus.Equals("conflicts", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// How many reviewers have approved. The author counts if they voted, because Azure DevOps
    /// lets an author approve their own pull request and showing otherwise would not match what
    /// the web interface says.
    /// </summary>
    public int Approvals => Reviewers.Count(reviewer => reviewer.IsApproval);

    public int Rejections => Reviewers.Count(reviewer => reviewer.IsBlocking);

    public bool IsRejected => Reviewers.Any(reviewer => reviewer.Verdict == ReviewerVote.Rejected);

    public bool IsWaitingForAuthor =>
        !IsRejected && Reviewers.Any(reviewer => reviewer.Verdict == ReviewerVote.WaitingForAuthor);

    /// <summary>How long it has been open, or how long it was open for.</summary>
    public TimeSpan? Age(DateTimeOffset now) => CreatedAt is null
        ? null
        : (ClosedAt ?? now) - CreatedAt.Value;

    public PullRequestReviewer? ReviewerById(string identityId) =>
        string.IsNullOrEmpty(identityId)
            ? null
            : Reviewers.FirstOrDefault(reviewer =>
                reviewer.Id.Equals(identityId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether this one is waiting for a particular person to vote - the figure the tab badge
    /// shows.
    ///
    /// Four conditions, and every one of them earns its place. It has to be open, because a
    /// completed pull request is not waiting for anything. It must not be a draft, because a
    /// draft is not asking yet. The person has to actually be on it as a reviewer. And they must
    /// not be its author: Azure DevOps adds the author to the reviewers with no vote, so without
    /// that last clause the badge counts your own open pull requests as work waiting for you.
    /// </summary>
    public bool AwaitsVoteFrom(string identityId) =>
        State == PullRequestState.Active &&
        !IsDraft &&
        !CreatedById.Equals(identityId, StringComparison.OrdinalIgnoreCase) &&
        ReviewerById(identityId) is { Vote: 0 };

    /// <summary>
    /// Reduces the API's <c>status</c> to the enum. An unrecognised word becomes
    /// <see cref="PullRequestState.Unknown"/> rather than being guessed at, and the caller keeps
    /// the original so it can still be shown.
    /// </summary>
    public static PullRequestState ReadState(string? status) => (status ?? "").ToLowerInvariant() switch
    {
        "active" => PullRequestState.Active,
        "completed" => PullRequestState.Completed,
        "abandoned" => PullRequestState.Abandoned,
        "notset" => PullRequestState.NotSet,
        _ => PullRequestState.Unknown,
    };
}

/// <summary>
/// A repository, for the filter list. Disabled ones are dropped before this list is built: a
/// disabled repository accepts no pull requests, so offering it as a filter is offering a choice
/// whose only possible answer is an empty list.
/// </summary>
public sealed record GitRepository(string Id, string Name, bool IsDisabled);
