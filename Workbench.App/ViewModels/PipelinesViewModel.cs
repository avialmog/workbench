using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Workbench.Core;

namespace Workbench.App.ViewModels;

public partial class PipelinesViewModel(Session session) : ViewModelBase
{
    private CancellationTokenSource? inFlight;

    public ObservableCollection<RunRow> Runs { get; } = [];
    public ObservableCollection<DefinitionFilter> Definitions { get; } = [];

    [ObservableProperty] public partial RunRow? Selected { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string Status { get; set; } =
        "Not connected. Add an organization and a token in Settings.";

    public int[] Counts { get; } = [25, 50, 100, 200];

    [ObservableProperty] public partial int CountIndex { get; set; } = 1;

    /// <summary>
    /// How many runs are still going. Shown in the tab header, because the reason to keep this
    /// window open is to see that number change without looking.
    /// </summary>
    [ObservableProperty] public partial int RunningCount { get; set; }

    [ObservableProperty] public partial int FailedCount { get; set; }

    /// <summary>
    /// Whether to show the count badge at all. A separate property because XAML will not turn an
    /// int into the bool that IsVisible wants, and a badge reading "0" is worse than no badge.
    /// </summary>
    public bool HasRunning => RunningCount > 0;

    public bool HasFailures => FailedCount > 0;

    partial void OnRunningCountChanged(int value) => OnPropertyChanged(nameof(HasRunning));

    partial void OnFailedCountChanged(int value) => OnPropertyChanged(nameof(HasFailures));

    partial void OnCountIndexChanged(int value) => Reload();

    private void Reload()
    {
        if (session.HasPipelines) _ = LoadAsync();
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (session.Pipelines is not { } client)
        {
            // Said plainly, because reading work items from Jira and leaving Azure DevOps
            // unconfigured is a perfectly reasonable thing to have done.
            Status = "Pipelines come from Azure DevOps. Add an organization and a token in Settings.";
            Runs.Clear();
            return;
        }

        var previous = inFlight;
        inFlight = new CancellationTokenSource();
        var token = inFlight.Token;
        previous?.Cancel();
        previous?.Dispose();

        IsBusy = true;
        Error = null;
        try
        {
            if (Definitions.Count == 0) await LoadDefinitionsAsync(client, token);

            var chosen = Definitions.Where(d => d.Selected).Select(d => d.Id).ToArray();
            var runs = await client.GetRunsAsync(Counts[CountIndex], chosen, token);
            if (token.IsCancellationRequested) return;

            // The selection is restored by run id rather than by row, because every row object is
            // new after a refresh and an auto-refreshing list that keeps losing the selected run
            // cannot be read.
            var selectedId = Selected?.Run.Id;

            Runs.Clear();
            foreach (var run in runs) Runs.Add(new RunRow(run));

            if (selectedId is { } id)
                Selected = Runs.FirstOrDefault(r => r.Run.Id == id);

            RunningCount = runs.Count(r => r.Outcome is RunOutcome.Running or RunOutcome.Waiting);
            FailedCount = runs.Count(r => r.Outcome is RunOutcome.Failed);

            Status = runs.Count == 0
                ? "No runs match."
                : $"{runs.Count} runs · {RunningCount} in flight · {FailedCount} failed";
        }
        catch (OperationCanceledException)
        {
        }
        catch (TrackerException error)
        {
            Error = error.Message;
            Status = "Could not load runs.";
        }
        finally
        {
            if (!token.IsCancellationRequested) IsBusy = false;
        }
    }

    private async Task LoadDefinitionsAsync(AzureDevOpsClient client, CancellationToken token)
    {
        try
        {
            foreach (var definition in await client.ListDefinitionsAsync(token))
                Definitions.Add(new DefinitionFilter(definition, this));
        }
        catch (TrackerException)
        {
            // Same reasoning as the work item types: an empty filter means "all pipelines", so
            // the run list is unaffected.
        }
    }

    /// <summary>
    /// Re-reads the durations of runs that have not finished, without going to the server. The
    /// window ticks once a second; asking the API that often would be both rude and pointless,
    /// since a run's elapsed time is computable from its start.
    /// </summary>
    public void Tick()
    {
        foreach (var row in Runs)
            if (!row.Run.IsFinished)
                row.Retime();
    }

    [RelayCommand]
    private void OpenInBrowser()
    {
        if (Selected is { } row && session.Pipelines is { } client)
            Browser.Open(client.Connection.BuildPage(row.Run.Id));
    }

    [RelayCommand]
    private void ClearFilters()
    {
        foreach (var definition in Definitions) definition.SetWithoutReloading(false);
        Reload();
    }

    public void OnSessionChanged()
    {
        Runs.Clear();
        Definitions.Clear();
        RunningCount = 0;
        FailedCount = 0;
        Status = session.HasPipelines ? "Loading…" : "Not connected.";
        if (session.HasPipelines) _ = LoadAsync();
    }

    /// <summary>
    /// A run as the list shows it. The wrapper exists for one reason: the elapsed time of an
    /// unfinished run changes every second, and a record cannot raise a change notification.
    /// </summary>
    public sealed partial class RunRow(PipelineRun run) : ObservableObject
    {
        public PipelineRun Run { get; } = run;

        public string Elapsed => Run.Duration(DateTimeOffset.UtcNow) switch
        {
            null => "",
            { TotalHours: >= 1 } span => $"{(int)span.TotalHours}h {span.Minutes:00}m",
            { TotalMinutes: >= 1 } span => $"{(int)span.TotalMinutes}m {span.Seconds:00}s",
            var span => $"{span.Value.Seconds}s",
        };

        public string Queued => Run.QueuedAt is { } at ? at.ToLocalTime().ToString("ddd HH:mm") : "";

        public string Glyph => Run.Outcome switch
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
            RunOutcome.Succeeded => "Succeeded",
            RunOutcome.PartiallySucceeded => "Partly succeeded",
            RunOutcome.Failed => "Failed",
            RunOutcome.Canceled => "Canceled",
            RunOutcome.Running => "Running",
            RunOutcome.Waiting => "Waiting",
            _ => string.IsNullOrEmpty(Run.RawResult)
                ? $"Status “{Run.RawStatus}”"
                : $"Result “{Run.RawResult}”",
        };

        public void Retime() => OnPropertyChanged(nameof(Elapsed));
    }

    public sealed partial class DefinitionFilter(PipelineDefinition definition, PipelinesViewModel owner)
        : ObservableObject
    {
        private bool quiet;

        public int Id { get; } = definition.Id;
        public string Name { get; } = definition.DisplayName;

        [ObservableProperty] public partial bool Selected { get; set; }

        partial void OnSelectedChanged(bool value)
        {
            if (!quiet) owner.Reload();
        }

        public void SetWithoutReloading(bool value)
        {
            quiet = true;
            try { Selected = value; }
            finally { quiet = false; }
        }
    }
}
