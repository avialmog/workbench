namespace Workbench.Core;

/// <summary>Which tracker the work items are read from.</summary>
public enum WorkItemSourceKind
{
    AzureDevOps,
    Jira,
}

/// <summary>
/// One work item, from either tracker.
///
/// The two are not the same thing underneath and this type does not pretend otherwise: it carries
/// what both have and what the list shows, and leaves the rest. Jira has no iteration path, Azure
/// DevOps has no issue key separate from its id, and a model that invented either would be
/// lying in a column.
/// </summary>
public sealed record WorkItem
{
    /// <summary>The tracker's numeric id. For Jira this is the internal id, not the key.</summary>
    public required int Id { get; init; }

    /// <summary>
    /// What a person calls this item: "PROJ-412" in Jira, "412" in Azure DevOps. This is what the
    /// list shows and what gets quoted in a message to a colleague.
    /// </summary>
    public required string Key { get; init; }

    public required string Type { get; init; }
    public required string Title { get; init; }
    public required string State { get; init; }

    /// <summary>The display name, or an empty string when nobody is assigned.</summary>
    public string AssignedTo { get; init; } = "";

    /// <summary>Who raised it: Jira's reporter, and in Azure DevOps whoever created it.</summary>
    public string Reporter { get; init; } = "";

    public DateTimeOffset? ChangedDate { get; init; }
    public DateTimeOffset? CreatedDate { get; init; }

    /// <summary>
    /// Azure DevOps' iteration path, or the name of the Jira sprint. Empty when the item is in none,
    /// and for a Jira site that will not say which of its custom fields holds the sprint.
    /// </summary>
    public string IterationPath { get; init; } = "";

    public string Tags { get; init; } = "";

    /// <summary>
    /// Text, not a number: Azure DevOps grades priority 1 to 4 and Jira names it ("High",
    /// "Blocker"), and the column shows whichever the tracker said.
    /// </summary>
    public string Priority { get; init; } = "";

    /// <summary>
    /// Where to open it. Built by whichever source produced the item, because only that source
    /// knows its tracker's web address - which in both cases is not the API address.
    /// </summary>
    public Uri? Url { get; init; }

    /// <summary>
    /// Whether this is still being worked on. Each source decides: Azure DevOps by the state
    /// name, Jira by its status category, which is a fact the API states rather than a name this
    /// program has to recognise.
    /// </summary>
    public required bool IsOpen { get; init; }

    /// <summary>The last iteration path segment, which is the sprint name people use.</summary>
    public string Sprint => IterationPath.Split('\\').LastOrDefault() ?? "";
}

/// <summary>
/// Git references as the API gives them, turned into what a person reads.
///
/// "refs/heads/main" is not how anyone says it. Tags and pull request refs get the same
/// treatment; anything else is left alone rather than truncated into something misleading - a
/// ref this program does not recognise is shown whole, because a guess at its shape would hide
/// which ref it actually was.
///
/// Shared by the pipeline runs and the pull requests, which is the whole reason it is not a
/// private method on one of them: both show a branch, and two copies of this would be two
/// chances to shorten the same ref two different ways.
/// </summary>
public static class GitRef
{
    public static string Shorten(string reference) => reference switch
    {
        var r when r.StartsWith("refs/heads/", StringComparison.Ordinal) => r["refs/heads/".Length..],
        var r when r.StartsWith("refs/tags/", StringComparison.Ordinal) => "tag " + r["refs/tags/".Length..],
        var r when r.StartsWith("refs/pull/", StringComparison.Ordinal) =>
            "PR " + r["refs/pull/".Length..].Split('/').FirstOrDefault(),
        var r => r,
    };
}

/// <summary>
/// The outcome of a pipeline run, reduced from the two separate fields the API uses. A run has a
/// <c>status</c> while it is alive and a <c>result</c> once it is not, and either can be absent;
/// a list that has to colour one cell needs a single value.
/// </summary>
public enum RunOutcome
{
    /// <summary>Queued, or waiting on an approval or an agent.</summary>
    Waiting,

    Running,
    Succeeded,

    /// <summary>Green with warnings, or some jobs failed and the run continued.</summary>
    PartiallySucceeded,

    Failed,
    Canceled,

    /// <summary>A status or result string this program has not seen before.</summary>
    Unknown,
}

public sealed record PipelineRun
{
    public required int Id { get; init; }

    /// <summary>The run number Azure DevOps shows, which is not the id - "20261216.3".</summary>
    public required string Number { get; init; }

    public required string PipelineName { get; init; }

    /// <summary>Which pipeline it was a run of, for running it again.</summary>
    public int DefinitionId { get; init; }

    public required RunOutcome Outcome { get; init; }

    /// <summary>The raw status and result, kept so an unknown outcome can still be read.</summary>
    public string RawStatus { get; init; } = "";
    public string RawResult { get; init; } = "";

    public DateTimeOffset? QueuedAt { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }

    public string Branch { get; init; } = "";
    public string RequestedFor { get; init; } = "";

    /// <summary>
    /// The identity id of <see cref="RequestedFor"/>, which is what the runs can be filtered by.
    /// An account that runs pipelines without being in any team - a schedule, a service - is
    /// offered in the filter through this, since the list of people would not have it.
    /// </summary>
    public string RequestedForId { get; init; } = "";

    public string Reason { get; init; } = "";

    /// <summary>
    /// How long the run took, or how long it has been going. A run that has started but not
    /// finished is measured against now, which is what makes the duration column tick.
    /// </summary>
    public TimeSpan? Duration(DateTimeOffset now) => StartedAt is null
        ? null
        : (FinishedAt ?? now) - StartedAt.Value;

    public bool IsFinished => FinishedAt is not null;

    /// <summary>The branch as a person reads it. See <see cref="GitRef.Shorten"/>.</summary>
    public string ShortBranch => GitRef.Shorten(Branch);

    public static RunOutcome ReadOutcome(string? status, string? result) =>
        (result ?? "").ToLowerInvariant() switch
        {
            "succeeded" => RunOutcome.Succeeded,
            "partiallysucceeded" => RunOutcome.PartiallySucceeded,
            "failed" => RunOutcome.Failed,
            "canceled" or "cancelled" => RunOutcome.Canceled,
            // No result yet, so the status is the whole story.
            _ => (status ?? "").ToLowerInvariant() switch
            {
                "inprogress" => RunOutcome.Running,
                "notstarted" or "postponed" => RunOutcome.Waiting,
                "cancelling" => RunOutcome.Canceled,
                // "completed" with no result is not a state the API documents, but it is one a
                // run in the middle of being recorded can be read in.
                "completed" => RunOutcome.Unknown,
                _ => RunOutcome.Unknown,
            },
        };
}

/// <summary>A pipeline, for the filter list.</summary>
public sealed record PipelineDefinition(int Id, string Name, string Folder)
{
    public string DisplayName => string.IsNullOrEmpty(Folder) || Folder == "\\"
        ? Name
        : $"{Folder.Trim('\\')} / {Name}";
}

public sealed record ProjectSummary(string Id, string Name, string Description);
