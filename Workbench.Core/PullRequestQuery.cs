using System.Globalization;

namespace Workbench.Core;

/// <summary>Whose pull requests the list is about.</summary>
public enum PullRequestScope
{
    /// <summary>Ones this credential's owner has been asked to review.</summary>
    AwaitingMyReview,

    /// <summary>Ones they opened.</summary>
    CreatedByMe,

    /// <summary>Every pull request in the project, which on a busy project is a lot.</summary>
    Everyone,
}

/// <summary>
/// Which states to ask for. These are the API's own <c>PullRequestStatus</c> values, minus
/// <c>notSet</c> - which is a default rather than something anyone filters by.
/// </summary>
public enum PullRequestStatusFilter
{
    Active,
    Completed,
    Abandoned,
    All,
}

/// <summary>
/// The filters above the pull request list, as query parameters rather than as a query language.
///
/// This is the one place where the pull request list differs in kind from the work item list and
/// it is worth being plain about why. Work items are asked for in WIQL or JQL, a language this
/// program writes; pull requests are asked for with <c>searchCriteria.*</c> parameters, which the
/// API defines. So there is nothing to escape and no grammar to get wrong - but there is also
/// nothing to filter by that the API does not already offer, which is why there is no title
/// search here and no way to hide drafts. Both could be done to the rows after they arrive, and
/// neither is: a count under a locally filtered list is a count of a page rather than of the
/// project, and that is the distinction this program is built to preserve.
/// </summary>
public sealed record PullRequestQuery
{
    public PullRequestScope Scope { get; init; } = PullRequestScope.AwaitingMyReview;

    public PullRequestStatusFilter Status { get; init; } = PullRequestStatusFilter.Active;

    /// <summary>
    /// One repository, or every repository when empty. Singular rather than a list because
    /// <c>searchCriteria.repositoryId</c> takes one id - unlike the pipelines filter, which can
    /// name several definitions in one request.
    /// </summary>
    public string RepositoryId { get; init; } = "";

    /// <summary>
    /// The identity the scope is about, as the id Azure DevOps knows it by. Supplied by the
    /// caller rather than looked up here, because this record is meant to be checkable without a
    /// server; <see cref="AzureDevOpsClient.MyIdentityIdAsync"/> is where it comes from.
    /// </summary>
    public string IdentityId { get; init; } = "";

    /// <summary>
    /// Whether this scope is about a particular person. A scope that needs an identity and has
    /// not been given one must not be sent: dropping the criterion would turn "mine" into
    /// "everyone's" and answer a question nobody asked, with a list that looks perfectly
    /// plausible.
    /// </summary>
    public bool NeedsIdentity => Scope != PullRequestScope.Everyone;

    public bool IsReadyToSend => !NeedsIdentity || !string.IsNullOrEmpty(IdentityId);

    /// <summary>The API's word for each status, which is not the same as the enum's name.</summary>
    public string StatusCriterion => Status switch
    {
        PullRequestStatusFilter.Active => "active",
        PullRequestStatusFilter.Completed => "completed",
        PullRequestStatusFilter.Abandoned => "abandoned",
        _ => "all",
    };

    /// <summary>
    /// The query parameters, in the order they are written into the address. Order matters to
    /// nobody but a reader, and a reader is exactly who this is for.
    /// </summary>
    public IReadOnlyList<(string Key, string Value)> ToParameters(int top)
    {
        var parameters = new List<(string, string)>
        {
            ("searchCriteria.status", StatusCriterion),
        };

        if (!string.IsNullOrEmpty(RepositoryId))
            parameters.Add(("searchCriteria.repositoryId", RepositoryId));

        if (NeedsIdentity && !string.IsNullOrEmpty(IdentityId))
            parameters.Add((Scope == PullRequestScope.CreatedByMe
                ? "searchCriteria.creatorId"
                : "searchCriteria.reviewerId", IdentityId));

        parameters.Add(("$top", top.ToString(CultureInfo.InvariantCulture)));
        return parameters;
    }

    /// <summary>
    /// The request as it goes on the wire, for the line under the filters. The work item list
    /// shows its WIQL for the same reason: when a list comes back empty the first useful question
    /// is what was actually asked.
    ///
    /// This includes the identity id, which is the one part a person cannot verify at a glance -
    /// and the most likely thing to be wrong, since the API documents these criteria as taking
    /// "this identity" without saying which of an identity's several ids it means.
    /// </summary>
    public string Describe(int top) =>
        "git/pullrequests?" + string.Join("&", ToParameters(top).Select(p => $"{p.Key}={p.Value}"));
}
