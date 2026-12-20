using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Workbench.Core;

namespace Workbench.App.ViewModels;

public partial class WorkItemsViewModel(Session session) : ViewModelBase
{
    private CancellationTokenSource? inFlight;

    /// <summary>Everything the last query returned; <see cref="Items"/> is what the search left.</summary>
    private IReadOnlyList<WorkItemRow> loaded = [];

    public ObservableCollection<WorkItemRow> Items { get; } = [];

    /// <summary>The project's own work item types, filled in on the first load.</summary>
    public ObservableCollection<NamedFilter> Types { get; } = [];

    /// <summary>Every state those types can be in, filled in alongside them.</summary>
    public ObservableCollection<NamedFilter> States { get; } = [];

    [ObservableProperty] public partial WorkItemRow? Selected { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string Status { get; set; } =
        Localization.Strings["workStatusNotConnected"];

    // ---- the search box above the list ------------------------------------------------------

    /// <summary>What the search box holds. See <see cref="ListSearch"/>.</summary>
    [ObservableProperty] public partial string Find { get; set; } = "";

    partial void OnFindChanged(string value) => ShowMatches();

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(StatusLine));

    /// <summary>The status, or while searching, how many of the loaded rows are showing.</summary>
    public string StatusLine => string.IsNullOrWhiteSpace(Find) || loaded.Count == 0
        ? Status
        : Text.Format("findShown", Items.Count, loaded.Count);

    /// <summary>
    /// Puts new results in the rows there already are, so that a refresh leaves open rows open. A
    /// row with unsaved changes stays even if the query no longer finds it: what someone has typed
    /// is not the server's to take away.
    /// </summary>
    internal void Show(IReadOnlyList<WorkItem> items)
    {
        var existing = loaded.DistinctBy(row => row.Item.Id).ToDictionary(row => row.Item.Id);
        var found = items.Select(item =>
        {
            if (!existing.TryGetValue(item.Id, out var row)) return new WorkItemRow(item, () => session.WorkItems, Names);
            row.Item = item;
            return row;
        }).ToList();

        loaded = [.. loaded.Where(row => row.IsDirty && !found.Contains(row)), .. found];
        ShowMatches();
    }

    private void Clear()
    {
        loaded = [];
        ShowMatches();
    }

    private void ShowMatches()
    {
        var selected = Selected;
        Rows.Sync(Items, [.. Sort.Apply(loaded, row => SortKey(Sort.Column, row.Item))
            .Where(row => ListSearch.Matches(Find, row.Item.Key, row.Item.Title, row.Item.Type, row.Item.State,
                row.Item.AssignedTo, row.Item.Reporter, row.Item.Sprint, row.Item.Tags))]);

        Selected = selected is not null && Items.Contains(selected) ? selected : null;
        OnPropertyChanged(nameof(StatusLine));
    }

    // ---- sorting ----------------------------------------------------------------------------

    /// <summary>Starts as the order the server answers in, so the arrow is true from the start.</summary>
    [ObservableProperty] public partial ListSort Sort { get; set; } = NewestFirst;

    private static readonly ListSort NewestFirst = new("changed", true);

    partial void OnSortChanged(ListSort value) => ShowMatches();

    [RelayCommand]
    private void SortBy(string column) =>
        Sort = Sort.Click(column, startsDescending: column is "changed");

    internal static object? SortKey(string column, WorkItem item) => column switch
    {
        "title" => item.Title,
        "id" => KeyOrder(item.Key),
        "type" => item.Type,
        "sprint" => item.Sprint,
        "state" => item.State,
        "assigned" => item.AssignedTo,
        "reporter" => item.Reporter,
        "changed" => item.ChangedDate,
        _ => throw new ArgumentOutOfRangeException(nameof(column), column, "No such column."),
    };

    /// <summary>FAB-9 before FAB-10, which comparing them as text gets the wrong way round.</summary>
    private static (string Project, long Number) KeyOrder(string key)
    {
        var digits = key.Length;
        while (digits > 0 && char.IsAsciiDigit(key[digits - 1])) digits--;
        return (key[..digits], long.TryParse(key[digits..], out var number) ? number : 0);
    }

    // ---- filters ----------------------------------------------------------------------------

    // ---- people -----------------------------------------------------------------------------

    private IReadOnlyList<Person> people = [];
    private bool askedForPeople;

    /// <summary>
    /// The names offered wherever a person is chosen. Those already in the rows are added, for the
    /// person who is assigned something without being in the project's list - and so that there is
    /// still something to offer if the list could not be read.
    /// </summary>
    private IReadOnlyList<string> Names() =>
    [
        .. people.Select(p => p.Name)
            .Concat(loaded.SelectMany(row => new[] { row.Item.AssignedTo, row.Item.Reporter }))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase),
    ];

    /// <summary>Alongside the rows rather than before them: it can take several requests.</summary>
    private async Task LoadPeopleAsync(IWorkItemSource client)
    {
        askedForPeople = true;
        try
        {
            var found = await client.ListPeopleAsync();
            if (!ReferenceEquals(client, session.WorkItems)) return;
            people = found;
            RenewScopes(ScopeIndex);
        }
        catch (TrackerException)
        {
            // Costs the names in the filter. A person can still be typed.
        }
    }

    private bool renewingScopes;

    /// <summary>
    /// Replacing a ComboBox's items clears its selection, so it is put back - and neither of those
    /// is someone changing the filter, so neither runs the query.
    /// </summary>
    private void RenewScopes(int scope)
    {
        renewingScopes = true;
        try
        {
            OnPropertyChanged(nameof(ScopeNames));
            ScopeIndex = Clamp(scope, ScopeNames.Length);
        }
        finally
        {
            renewingScopes = false;
        }
    }

    /// <summary>The three that always apply, then everyone in the project by name.</summary>
    public string[] ScopeNames =>
    [
        Text["scopeAssignedToMe"], Text["scopeOpenedByMe"], Text["scopeEveryone"],
        .. people.Select(p => p.Name),
    ];

    private const int FixedScopes = 3;

    [ObservableProperty] public partial int ScopeIndex { get; set; }
    [ObservableProperty] public partial bool OpenOnly { get; set; } = true;
    [ObservableProperty] public partial string Search { get; set; } = "";

    public string[] RecencyNames =>
        [Text["recencyAny"], Text["recency7"], Text["recency30"], Text["recency90"]];
    private static readonly int?[] RecencyDays = [null, 7, 30, 90];

    [ObservableProperty] public partial int RecencyIndex { get; set; }

    /// <summary>
    /// Clamped, because replacing a ComboBox's items resets its selection to -1 and writes that
    /// back here - which happens every time the language changes, and would otherwise be an
    /// index out of range on the very next query rather than a visible mistake.
    /// </summary>
    private static int Clamp(int index, int length) => Math.Clamp(index, 0, length - 1);

    public WorkItemQuery Query => new()
    {
        Scope = (WorkItemScope)Clamp(ScopeIndex, FixedScopes),
        AssignedTo = people.ElementAtOrDefault(ScopeIndex - FixedScopes)?.Id,
        OpenOnly = OpenOnly,
        TitleContains = Search,
        ChangedWithinDays = RecencyDays[Clamp(RecencyIndex, RecencyDays.Length)],
        Sprints = ChosenSprints,
        Types = [.. Types.Where(t => t.Selected).Select(t => t.Name)],
        States = [.. States.Where(s => s.Selected).Select(s => s.Name)],
    };

    /// <summary>A ticked state overrides "open only", so the box is greyed out to say so.</summary>
    public bool OpenOnlyApplies => !States.Any(s => s.Selected);

    // ---- a query of one's own ---------------------------------------------------------------

    /// <summary>Whether the query box is open. The filters are out of play while it is.</summary>
    [ObservableProperty] public partial bool IsCustomQuery { get; set; }

    [ObservableProperty] public partial string CustomQuery { get; set; } = "";

    /// <summary>
    /// The query as last run, apart from the box it is typed in, so that Refresh repeats what is
    /// on screen instead of sending whatever is half written.
    /// </summary>
    private string? ranQuery;

    /// <summary>Opens the box on what the filters were asking, which is the easiest place to start.</summary>
    [RelayCommand]
    private void WriteQuery()
    {
        CustomQuery = QueryText;
        QueryName = "";
        IsCustomQuery = true;
    }

    // ---- saved queries ----------------------------------------------------------------------

    /// <summary>The ones written for the tracker in use; the other's would not run here.</summary>
    public ObservableCollection<SavedQuery> SavedQueries { get; } = [];

    [ObservableProperty] public partial string QueryName { get; set; } = "";

    /// <summary>Whether the name in the box is one already saved, and so can be deleted.</summary>
    public bool IsSavedQuery => SavedQueries.Any(q => q.IsNamed(QueryName));

    partial void OnQueryNameChanged(string value) => OnPropertyChanged(nameof(IsSavedQuery));

    [RelayCommand]
    private Task UseSavedQuery(SavedQuery query)
    {
        CustomQuery = query.Text;
        QueryName = query.Name;
        IsCustomQuery = true;
        return RunQuery();
    }

    /// <summary>Saving under a name already used replaces that query, which is how one is changed.</summary>
    [RelayCommand]
    private void SaveQuery()
    {
        var (name, text) = (QueryName.Trim(), CustomQuery.Trim());
        if (name.Length == 0 || text.Length == 0)
        {
            Error = Text["queryNameNeeded"];
            return;
        }

        ChangeSaved(
            all => [.. all.Where(q => !IsHere(q, name)), new SavedQuery(name, text, session.Settings.WorkItemSource)],
            Text.Format("querySaved", name));
    }

    /// <summary>The text stays in the box, so a query deleted by mistake can be saved again.</summary>
    [RelayCommand]
    private void DeleteQuery()
    {
        var name = QueryName.Trim();
        ChangeSaved(all => [.. all.Where(q => !IsHere(q, name))], Text.Format("queryDeleted", name));
    }

    private bool IsHere(SavedQuery query, string name) =>
        query.Source == session.Settings.WorkItemSource && query.IsNamed(name);

    private void ChangeSaved(Func<IReadOnlyList<SavedQuery>, IReadOnlyList<SavedQuery>> change, string done)
    {
        try
        {
            SavedQueryStore.Save(change(SavedQueryStore.Load()));
            Error = null;
            Status = done;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Error = error.Message;
        }

        ReadSavedQueries();
    }

    private void ReadSavedQueries()
    {
        SavedQueries.Clear();
        try
        {
            foreach (var query in SavedQueryStore.Load()
                         .Where(q => q.Source == session.Settings.WorkItemSource)
                         .OrderBy(q => q.Name, StringComparer.CurrentCultureIgnoreCase))
                SavedQueries.Add(query);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Error = error.Message;
        }

        OnPropertyChanged(nameof(IsSavedQuery));
    }

    [RelayCommand]
    private Task RunQuery()
    {
        if (string.IsNullOrWhiteSpace(CustomQuery)) return Task.CompletedTask;
        ranQuery = CustomQuery.Trim();
        Sort = ListSort.AsGiven;
        return LoadAsync();
    }

    [RelayCommand]
    private void UseFilters()
    {
        LeaveCustomQuery();
        Reload();
    }

    private void LeaveCustomQuery()
    {
        IsCustomQuery = false;
        if (ranQuery is null) return;
        ranQuery = null;
        Sort = NewestFirst;
    }

    /// <summary>
    /// The query as the tracker will receive it - WIQL for Azure DevOps, JQL for Jira - shown
    /// under the filters so nothing is a black box.
    /// </summary>
    public string QueryText => session.WorkItems?.Render(Query) ?? Query.ToWiql();

    /// <summary>Which tracker these rows came from, for the heading above them.</summary>
    public string SourceName => session.WorkItems?.Name ?? "";

    // Any filter change re-runs the query; the server does the filtering, so there is nothing to
    // filter here and no stale local copy to keep in step.
    partial void OnScopeIndexChanged(int value)
    {
        if (!renewingScopes) Reload();
    }

    partial void OnOpenOnlyChanged(bool value) => Reload();
    partial void OnRecencyIndexChanged(int value) => Reload();

    private void Reload()
    {
        OnPropertyChanged(nameof(QueryText));
        OnPropertyChanged(nameof(OpenOnlyApplies));
        if (session.HasWorkItems) _ = LoadAsync();
    }

    /// <summary>
    /// Typing in the search box does not hit the server on every keystroke. The text is sent when
    /// the box is committed - Enter, or focus leaving it - which the view binds to this command.
    /// </summary>
    [RelayCommand]
    private Task CommitSearch()
    {
        OnPropertyChanged(nameof(QueryText));
        return LoadAsync();
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (session.WorkItems is not { } client)
        {
            Status = Text[session.Settings.WorkItemSource == WorkItemSourceKind.Jira
                ? "workStatusJiraNotConfigured"
                : "workStatusNotConnected"];
            Clear();
            return;
        }

        // A filter changed while the last request was still out: that answer is now for the wrong
        // question, and letting both land means the list flickers between two filterings. The old
        // source is disposed after it is cancelled, which is the order that leaves no registered
        // callback holding a disposed source.
        var previous = inFlight;
        inFlight = new CancellationTokenSource();
        var token = inFlight.Token;
        previous?.Cancel();
        previous?.Dispose();

        IsBusy = true;
        Error = null;
        try
        {
            if (Types.Count == 0) await PrepareAsync(client, token);
            if (Types.Count == 0) await LoadNamesAsync(Types, client.ListTypesAsync, token);
            if (States.Count == 0) await LoadNamesAsync(States, client.ListStatesAsync, token);

            if (!askedForPeople) _ = LoadPeopleAsync(client);
            if (!askedForSprints) _ = LoadSprintsAsync(client);

            var items = ranQuery is { } query
                ? await client.RunQueryAsync(query, maxItems: 400, token)
                : await client.GetWorkItemsAsync(Query, maxItems: 400, token);
            if (token.IsCancellationRequested) return;

            Show(items);

            Status = items.Count switch
            {
                0 => Text["workStatusNone"],
                400 => Text.Format(ranQuery is null ? "workStatusCapped" : "workStatusCappedQuery", 400),
                1 => Text["workStatusOne"],
                var n => Text.Format("workStatusMany", n),
            };
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request; the newer one owns the status line now.
        }
        catch (TrackerException error)
        {
            Error = error.Message;
            Status = Text["workStatusFailed"];
        }
        finally
        {
            if (!token.IsCancellationRequested) IsBusy = false;
        }
    }

    private static async Task PrepareAsync(IWorkItemSource client, CancellationToken token)
    {
        try
        {
            await client.PrepareAsync(token);
        }
        catch (TrackerException)
        {
            // Costs the sprint column, not the list.
        }
    }

    private async Task LoadNamesAsync(ObservableCollection<NamedFilter> filters,
        Func<CancellationToken, Task<IReadOnlyList<string>>> list, CancellationToken token)
    {
        try
        {
            var names = await list(token);
            token.ThrowIfCancellationRequested();
            foreach (var name in names)
                filters.Add(new NamedFilter(name, this));
        }
        catch (TrackerException)
        {
            // These lists are a convenience. Losing one leaves its filter empty, which means
            // "every type" or "any state" - so the work item list itself still loads.
        }
    }

    [RelayCommand]
    private void OpenInBrowser() => OpenItem(Selected?.Item);

    /// <summary>What opens an address. A property so that the tests do not start a browser.</summary>
    internal Action<Uri> Opener { get; set; } = Browser.Open;

    private (int Id, DateTime At) lastOpened;

    /// <summary>A double click on the ID is two clicks, and should not open two tabs.</summary>
    [RelayCommand]
    private void OpenItem(WorkItem? item)
    {
        // The address comes with the item rather than being built here, because only the source
        // that produced it knows its tracker's web address - which in both cases is not the API
        // address the item was fetched from.
        if (item?.Url is not { } url) return;
        if (lastOpened.Id == item.Id && DateTime.UtcNow - lastOpened.At < TimeSpan.FromSeconds(1)) return;

        lastOpened = (item.Id, DateTime.UtcNow);
        Opener(url);
    }

    [RelayCommand]
    private void ClearFilters()
    {
        foreach (var filter in Types.Concat(States)) filter.SetWithoutReloading(false);
        Search = "";
        Find = "";
        ScopeIndex = 0;
        RecencyIndex = 0;
        chosenSprint = AnySprint;
        RenewSprints();
        OpenOnly = true;
        Reload();
    }

    public void OnSessionChanged()
    {
        Clear();
        Types.Clear();
        States.Clear();
        CloseNew();
        NewTypes.Clear();
        // A person of the other tracker's means nothing to this one.
        askedForPeople = false;
        people = [];
        RenewScopes(ScopeIndex < FixedScopes ? ScopeIndex : 0);
        // The other tracker's sprints are not this one's.
        ForgetSprints();
        // The other tracker would not understand it.
        LeaveCustomQuery();
        ReadSavedQueries();
        OnPropertyChanged(nameof(OpenOnlyApplies));
        OnPropertyChanged(nameof(QueryText));
        OnPropertyChanged(nameof(SourceName));
        Status = Text[session.HasWorkItems ? "workStatusLoading" : "workStatusNotConnected"];
        if (session.HasWorkItems) _ = LoadAsync();
    }

    /// <summary>
    /// The filter lists and the status line were all built in the old language, so they are
    /// rebuilt rather than left to the next load - which may never come, since nothing about
    /// switching language asks the server anything.
    /// </summary>
    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        var scope = ScopeIndex;
        var recency = RecencyIndex;
        RenewScopes(scope);
        OnPropertyChanged(nameof(RecencyNames));
        RecencyIndex = Clamp(recency, RecencyNames.Length);
        RenewSprints();

        OnPropertyChanged(nameof(QueryText));
        OnPropertyChanged(nameof(StatusLine));
        if (!session.HasWorkItems) Status = Text["workStatusNotConnected"];
    }

    /// <summary>One checkable type or state in the filter lists.</summary>
    public sealed partial class NamedFilter(string name, WorkItemsViewModel owner) : ObservableObject
    {
        private bool quiet;

        public string Name { get; } = name;

        [ObservableProperty] public partial bool Selected { get; set; }

        partial void OnSelectedChanged(bool value)
        {
            if (!quiet) owner.Reload();
        }

        /// <summary>
        /// Used by Clear, which unchecks every type and then reloads once. Without this, clearing
        /// six checked types would fire six queries and throw five of them away.
        /// </summary>
        public void SetWithoutReloading(bool value)
        {
            quiet = true;
            try { Selected = value; }
            finally { quiet = false; }
        }
    }
}
