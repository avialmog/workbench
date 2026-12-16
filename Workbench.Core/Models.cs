namespace Workbench.Core;

/// <summary>
/// One work item, flattened out of the API's `fields` dictionary into the dozen things the list
/// actually shows. The raw response nests every field under a string key and types them all as
/// JSON values; carrying that shape into the user interface would mean a dictionary lookup and a
/// cast at every binding.
/// </summary>
public sealed record WorkItem
{
    public required int Id { get; init; }
    public required string Type { get; init; }
    public required string Title { get; init; }
    public required string State { get; init; }

    /// <summary>The display name, or an empty string when nobody is assigned.</summary>
    public string AssignedTo { get; init; } = "";

    public DateTimeOffset? ChangedDate { get; init; }
    public DateTimeOffset? CreatedDate { get; init; }
    public string IterationPath { get; init; } = "";
    public string Tags { get; init; } = "";
    public int? Priority { get; init; }

    public bool IsOpen => !WorkItemQuery.TerminalStates.Contains(State, StringComparer.OrdinalIgnoreCase);

    /// <summary>The last iteration path segment, which is the sprint name people use.</summary>
    public string Sprint => IterationPath.Split('\\').LastOrDefault() ?? "";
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
    public required RunOutcome Outcome { get; init; }

    /// <summary>The raw status and result, kept so an unknown outcome can still be read.</summary>
    public string RawStatus { get; init; } = "";
    public string RawResult { get; init; } = "";

    public DateTimeOffset? QueuedAt { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }

    public string Branch { get; init; } = "";
    public string RequestedFor { get; init; } = "";
    public string Reason { get; init; } = "";

    /// <summary>
    /// How long the run took, or how long it has been going. A run that has started but not
    /// finished is measured against now, which is what makes the duration column tick.
    /// </summary>
    public TimeSpan? Duration(DateTimeOffset now) => StartedAt is null
        ? null
        : (FinishedAt ?? now) - StartedAt.Value;

    public bool IsFinished => FinishedAt is not null;

    /// <summary>
    /// "refs/heads/main" is how the API gives the branch and not how anyone reads it. Tags and
    /// pull request refs get the same treatment; anything else is left alone rather than
    /// truncated into something misleading.
    /// </summary>
    public string ShortBranch => Branch switch
    {
        var b when b.StartsWith("refs/heads/", StringComparison.Ordinal) => b["refs/heads/".Length..],
        var b when b.StartsWith("refs/tags/", StringComparison.Ordinal) => "tag " + b["refs/tags/".Length..],
        var b when b.StartsWith("refs/pull/", StringComparison.Ordinal) =>
            "PR " + b["refs/pull/".Length..].Split('/').FirstOrDefault(),
        var b => b,
    };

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
