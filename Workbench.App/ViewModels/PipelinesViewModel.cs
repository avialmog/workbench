using System;
using System.Collections.Generic;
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

    /// <summary>Every run fetched; <see cref="Runs"/> is what the search left.</summary>
    private IReadOnlyList<RunRow> loaded = [];

    public ObservableCollection<RunRow> Runs { get; } = [];
    public ObservableCollection<DefinitionFilter> Definitions { get; } = [];

    [ObservableProperty] public partial RunRow? Selected { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string Status { get; set; } =
        Localization.Strings["pipeStatusNotConnected"];

    // ---- the search box above the list ------------------------------------------------------

    /// <summary>What the search box holds. See <see cref="ListSearch"/>.</summary>
    [ObservableProperty] public partial string Find { get; set; } = "";

    partial void OnFindChanged(string value) => ShowMatches();

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(StatusLine));

    /// <summary>The status, or while searching, how many of the loaded rows are showing.</summary>
    public string StatusLine => string.IsNullOrWhiteSpace(Find) || loaded.Count == 0
        ? Status
        : Text.Format("findShown", Runs.Count, loaded.Count);

    /// <summary>
    /// Puts new results in the rows there already are. This runs on a timer, and a list that shut
    /// whatever was open in it every minute could not be read.
    /// </summary>
    internal void Show(IReadOnlyList<PipelineRun> runs)
    {
        var existing = loaded.DistinctBy(row => row.Run.Id).ToDictionary(row => row.Run.Id);
        loaded = [.. runs.Select(run =>
        {
            if (!existing.TryGetValue(run.Id, out var row)) return new RunRow(run, () => session.Pipelines);

            var wasGoing = !row.Run.IsFinished;
            row.Run = run;
            // A finished run has nothing new to say; one that was still going has.
            if (row.IsOpen && wasGoing) _ = row.ReadAsync();
            return row;
        })];
        ShowMatches();
    }

    private void ShowMatches()
    {
        var selected = Selected;
        Rows.Sync(Runs, [.. Sort.Apply(loaded, row => SortKey(Sort.Column, row))
            .Where(row => ListSearch.Matches(Find, row.Run.PipelineName, row.Run.Number, row.Run.ShortBranch,
                row.OutcomeText, row.Run.RequestedFor))]);

        Selected = selected is not null && Runs.Contains(selected) ? selected : null;
        OnPropertyChanged(nameof(StatusLine));
    }

    private void Count()
    {
        RunningCount = loaded.Count(r => r.Run.Outcome is RunOutcome.Running or RunOutcome.Waiting);
        FailedCount = loaded.Count(r => r.Run.Outcome is RunOutcome.Failed);
    }

    // ---- sorting ----------------------------------------------------------------------------

    /// <summary>Starts as the order the server answers in, so the arrow is true from the start.</summary>
    [ObservableProperty] public partial ListSort Sort { get; set; } = new("queued", true);

    partial void OnSortChanged(ListSort value) => ShowMatches();

    [RelayCommand]
    private void SortBy(string column) =>
        Sort = Sort.Click(column, startsDescending: column is "queued" or "run" or "took");

    internal static object? SortKey(string column, RunRow row) => column switch
    {
        "pipeline" => row.Run.PipelineName,
        // The id rather than the number, whose format each pipeline chooses for itself.
        "run" => row.Run.Id,
        "branch" => row.Run.ShortBranch,
        "outcome" => row.OutcomeText,
        "took" => row.Run.Duration(DateTimeOffset.UtcNow),
        "queued" => row.Run.QueuedAt,
        "for" => row.Run.RequestedFor,
        _ => throw new ArgumentOutOfRangeException(nameof(column), column, "No such column."),
    };

    // ---- whose runs -------------------------------------------------------------------------

    private IReadOnlyList<Person> people = [];
    private bool askedForPeople;

    /// <summary>
    /// Whoever the runs have been for that the list of people does not have, by identity id: a
    /// schedule, a service account, someone outside every team. Kept across refreshes, so that one
    /// chosen does not vanish from the list when its runs scroll out of the latest fetched.
    /// </summary>
    private readonly Dictionary<string, string> requesters = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The token's own identity id, for "Me"; empty until known, and then "Me" is not offered.</summary>
    private string myId = "";

    /// <summary>What is chosen, kept apart from the index, which moves whenever the list is rebuilt.</summary>
    private string chosenPerson = Anyone;

    private const string Anyone = "";
    private const string Me = "\u0001me";

    /// <summary>
    /// Anyone, me, the project's people, then the other requesters. Each by the id the server
    /// filters on: a person's unique name, a requester's identity id - both of which it takes.
    /// </summary>
    private IReadOnlyList<(string Key, string Name)> PersonChoices =>
    [
        (Anyone, Text["pipeAnyone"]),
        .. myId.Length > 0 ? new[] { (Me, Text["pipeMe"]) } : [],
        .. people.Select(p => (p.Id, p.Name)),
        .. requesters
            .Where(r => !people.Any(p => string.Equals(p.Name, r.Value, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(r => r.Value, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => (r.Key, r.Value)),
    ];

    public string[] PeopleNames => [.. PersonChoices.Select(c => c.Name)];

    [ObservableProperty] public partial int PersonIndex { get; set; }

    private bool renewingPeople;

    partial void OnPersonIndexChanged(int value)
    {
        if (renewingPeople || value < 0) return;
        chosenPerson = PersonChoices.ElementAtOrDefault(value).Key ?? Anyone;
        Reload();
    }

    /// <summary>The id to send, or null for anyone.</summary>
    private string? ChosenRequester => chosenPerson switch
    {
        Anyone => null,
        Me => myId,
        var id => id,
    };

    /// <summary>
    /// Replacing a ComboBox's items clears its selection, which is not a filter changing. The
    /// choice is put back by what it is, so a name added above it does not move it.
    /// </summary>
    private void RenewPeople()
    {
        renewingPeople = true;
        try
        {
            OnPropertyChanged(nameof(PeopleNames));
            var index = PersonChoices.Select(c => c.Key).ToList().IndexOf(chosenPerson);
            if (index < 0) chosenPerson = Anyone;
            PersonIndex = Math.Max(0, index);
        }
        finally
        {
            renewingPeople = false;
        }
    }

    /// <summary>Adds whoever the runs were for that is not offered yet.</summary>
    private void NoteRequesters(IReadOnlyList<PipelineRun> runs)
    {
        var added = false;
        foreach (var run in runs)
            if (run.RequestedForId.Length > 0 && run.RequestedFor.Length > 0 && run.RequestedForId != myId)
                added |= requesters.TryAdd(run.RequestedForId, run.RequestedFor);
        if (added) RenewPeople();
    }

    private async Task LoadPeopleAsync(AzureDevOpsClient client)
    {
        askedForPeople = true;
        try
        {
            var id = await client.MyIdentityIdAsync();
            if (!ReferenceEquals(client, session.Pipelines)) return;
            myId = id;
            requesters.Remove(id);
            RenewPeople();
        }
        catch (TrackerException)
        {
            // Costs "Me". The names are still offered, one's own among them.
        }

        try
        {
            var found = await client.ListPeopleAsync();
            if (!ReferenceEquals(client, session.Pipelines)) return;
            people = found;
            RenewPeople();
        }
        catch (TrackerException)
        {
            // Costs the project's people. Whoever the runs were for is still offered.
        }
    }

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
            Status = Text["pipeStatusNotConnected"];
            Show([]);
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
            if (!askedForPeople) _ = LoadPeopleAsync(client);

            var chosen = Definitions.Where(d => d.Selected).Select(d => d.Id).ToArray();
            var runs = await client.GetRunsAsync(Counts[Math.Clamp(CountIndex, 0, Counts.Length - 1)], chosen,
                ChosenRequester, token);
            if (token.IsCancellationRequested) return;

            Show(runs);
            NoteRequesters(runs);

            Count();

            Status = runs.Count == 0
                ? Text["pipeStatusNone"]
                : Text.Format("pipeStatusSummary", runs.Count, RunningCount, FailedCount);
        }
        catch (OperationCanceledException)
        {
        }
        catch (TrackerException error)
        {
            Error = error.Message;
            Status = Text["pipeStatusFailed"];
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
        Find = "";
        chosenPerson = Anyone;
        RenewPeople();
        Reload();
    }

    public void OnSessionChanged()
    {
        Show([]);
        CloseRunForm();
        Definitions.Clear();
        askedForPeople = false;
        people = [];
        // The other organization's people mean nothing here.
        requesters.Clear();
        myId = "";
        chosenPerson = Anyone;
        RenewPeople();
        RunningCount = 0;
        FailedCount = 0;
        Status = Text[session.HasPipelines ? "pipeStatusLoading" : "pipeStatusNotConnected"];
        if (session.HasPipelines) _ = LoadAsync();
    }

    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        RenewPeople();
        if (!session.HasPipelines) Status = Text["pipeStatusNotConnected"];
        // Each row renders its own outcome and duration, and a record cannot be told that the
        // language changed, so every row is asked to re-read.
        foreach (var row in loaded) row.Retranslate();
        OnPropertyChanged(nameof(StatusLine));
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
