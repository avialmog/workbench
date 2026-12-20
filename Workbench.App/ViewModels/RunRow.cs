using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Workbench.Core;

namespace Workbench.App.ViewModels;

/// <summary>
/// A run as the list shows it: one line, and under it, once opened, what the run did. The elapsed
/// time of an unfinished run changes every second, and a record cannot raise a notification.
/// </summary>
public sealed partial class RunRow(PipelineRun run, Func<AzureDevOpsClient?>? source = null) : ObservableObject
{
    private static Strings Text => Localization.Strings;

    [ObservableProperty] public partial PipelineRun Run { get; set; } = run;

    partial void OnRunChanged(PipelineRun value) => Retranslate();

    public string Elapsed => Took(Run.Duration(DateTimeOffset.UtcNow));

    internal static string Took(TimeSpan? duration) => duration switch
    {
        null => "",
        { TotalHours: >= 1 } span => Text.Format("pipeElapsedHours", (int)span.TotalHours, span.Minutes),
        { TotalMinutes: >= 1 } span => Text.Format("pipeElapsedMinutes", (int)span.TotalMinutes, span.Seconds),
        { } span => Text.Format("pipeElapsedSeconds", span.Seconds),
    };

    public string Queued => Run.QueuedAt is { } at ? at.ToLocalTime().ToString("ddd HH:mm") : "";

    public string Glyph => GlyphOf(Run.Outcome);

    internal static string GlyphOf(RunOutcome outcome) => outcome switch
    {
        RunOutcome.Succeeded => "✓",
        RunOutcome.PartiallySucceeded => "⚠",
        RunOutcome.Failed => "✕",
        RunOutcome.Canceled => "⌀",
        RunOutcome.Running => "▶",
        RunOutcome.Waiting => "○",
        _ => "?",
    };

    /// <summary>
    /// The outcome in words, including the server's own words when this program does not
    /// recognise the state. A row reading "?" with no explanation is worse than a long label.
    /// </summary>
    public string OutcomeText => Run.Outcome switch
    {
        RunOutcome.Succeeded => Text["outcomeSucceeded"],
        RunOutcome.PartiallySucceeded => Text["outcomePartly"],
        RunOutcome.Failed => Text["outcomeFailed"],
        RunOutcome.Canceled => Text["outcomeCanceled"],
        RunOutcome.Running => Text["outcomeRunning"],
        RunOutcome.Waiting => Text["outcomeWaiting"],
        // The server's own word, left as it came: inventing a Hebrew rendering of a status
        // nobody has seen before would be guessing twice over.
        _ => string.IsNullOrEmpty(Run.RawResult)
            ? Text.Format("outcomeUnknownStatus", Run.RawStatus)
            : Text.Format("outcomeUnknownResult", Run.RawResult),
    };

    public void Retime() => OnPropertyChanged(nameof(Elapsed));

    public void Retranslate()
    {
        OnPropertyChanged(nameof(Elapsed));
        OnPropertyChanged(nameof(Queued));
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(OutcomeText));
        if (detail is not null) Panel = new RunPanel(detail);
    }

    // ---- opened in the list -----------------------------------------------------------------

    private PipelineRunDetail? detail;

    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial bool IsReading { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial RunPanel? Panel { get; set; }

    /// <summary>The row itself while it is open, for the part under the line; otherwise nothing.</summary>
    public RunRow? Shown => IsOpen ? this : null;

    public string OpenGlyph => IsOpen ? "−" : "+";

    partial void OnIsOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(Shown));
        OnPropertyChanged(nameof(OpenGlyph));
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    public Task ToggleAsync()
    {
        IsOpen = !IsOpen;
        return IsOpen ? ReadAsync() : Task.CompletedTask;
    }

    [RelayCommand]
    public async Task ReadAsync()
    {
        if (source?.Invoke() is not { } client || IsReading) return;

        IsReading = true;
        Error = null;
        try
        {
            detail = await client.ReadRunDetailAsync(Run.Id);
            Panel = new RunPanel(detail);
        }
        catch (TrackerException error)
        {
            Error = error.Message;
        }
        finally
        {
            IsReading = false;
        }
    }
}

public sealed record RunFact(string Name, string Value);

/// <summary>One stage, job or step, set in by how deep it is.</summary>
public sealed record RunStepLine(RunStep Step)
{
    public Thickness Indent => new(Step.Depth * 20, 0, 0, 0);
    public string Glyph => RunRow.GlyphOf(Step.Outcome);
    public string Took => RunRow.Took(Step.StartedAt is { } from ? (Step.FinishedAt ?? DateTimeOffset.UtcNow) - from : null);
    public string Issues => string.Join("\n", Step.Issues);
    public bool HasIssues => Step.Issues.Count > 0;
}

/// <summary>What is written under an opened run.</summary>
public sealed class RunPanel(PipelineRunDetail detail)
{
    public IReadOnlyList<RunFact> Facts { get; } = [.. new (string Key, string Value)[]
        {
            ("factQueued", When(detail.Run.QueuedAt)),
            ("factStarted", When(detail.Run.StartedAt)),
            ("factFinished", When(detail.Run.FinishedAt)),
            ("factReason", detail.Run.Reason),
            ("pipeColBranch", detail.Run.ShortBranch),
            ("factCommit", detail.Commit),
            ("factMessage", detail.Message),
            ("factPool", detail.Queue),
            ("factValues", string.Join("\n", detail.Values)),
        }
        .Where(fact => fact.Value.Length > 0)
        .Select(fact => new RunFact(Localization.Strings[fact.Key], fact.Value))];

    public IReadOnlyList<RunStepLine> Steps { get; } = [.. detail.Steps.Select(step => new RunStepLine(step))];

    public bool HasSteps => Steps.Count > 0;

    private static string When(DateTimeOffset? at) => at?.ToLocalTime().ToString("dd MMM yyyy HH:mm:ss") ?? "";
}
