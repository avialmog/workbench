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

public partial class WorkItemsViewModel(Session session) : ViewModelBase
{
    private CancellationTokenSource? inFlight;

    public ObservableCollection<WorkItem> Items { get; } = [];

    /// <summary>The project's own work item types, filled in on the first load.</summary>
    public ObservableCollection<TypeFilter> Types { get; } = [];

    [ObservableProperty] public partial WorkItem? Selected { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string Status { get; set; } =
        "Not connected. Add an organization and a token in Settings.";

    // ---- filters ----------------------------------------------------------------------------

    public string[] ScopeNames { get; } = ["Assigned to me", "Opened by me", "Everyone"];

    [ObservableProperty] public partial int ScopeIndex { get; set; }
    [ObservableProperty] public partial bool OpenOnly { get; set; } = true;
    [ObservableProperty] public partial string Search { get; set; } = "";

    public string[] RecencyNames { get; } = ["Any time", "Last 7 days", "Last 30 days", "Last 90 days"];
    private static readonly int?[] RecencyDays = [null, 7, 30, 90];

    [ObservableProperty] public partial int RecencyIndex { get; set; }

    public WorkItemQuery Query => new()
    {
        Scope = (WorkItemScope)ScopeIndex,
        OpenOnly = OpenOnly,
        TitleContains = Search,
        ChangedWithinDays = RecencyDays[RecencyIndex],
        Types = [.. Types.Where(t => t.Selected).Select(t => t.Name)],
    };

    /// <summary>
    /// The query as the tracker will receive it - WIQL for Azure DevOps, JQL for Jira - shown
    /// under the filters so nothing is a black box.
    /// </summary>
    public string QueryText => session.WorkItems?.Render(Query) ?? Query.ToWiql();

    /// <summary>Which tracker these rows came from, for the heading above them.</summary>
    public string SourceName => session.WorkItems?.Name ?? "";

    // Any filter change re-runs the query; the server does the filtering, so there is nothing to
    // filter here and no stale local copy to keep in step.
    partial void OnScopeIndexChanged(int value) => Reload();
    partial void OnOpenOnlyChanged(bool value) => Reload();
    partial void OnRecencyIndexChanged(int value) => Reload();

    private void Reload()
    {
        OnPropertyChanged(nameof(QueryText));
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
            Status = session.Settings.WorkItemSource == WorkItemSourceKind.Jira
                ? "Jira is not configured. Add the site, your e-mail and an API token in Settings."
                : "Not connected. Add an organization and a token in Settings.";
            Items.Clear();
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
            if (Types.Count == 0) await LoadTypesAsync(client, token);

            var items = await client.GetWorkItemsAsync(Query, maxItems: 400, token);
            if (token.IsCancellationRequested) return;

            Items.Clear();
            foreach (var item in items) Items.Add(item);

            Status = items.Count switch
            {
                0 => "Nothing matches these filters.",
                400 => "First 400 matches, newest first.",
                1 => "1 work item.",
                var n => $"{n} work items.",
            };
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request; the newer one owns the status line now.
        }
        catch (TrackerException error)
        {
            Error = error.Message;
            Status = "Could not load work items.";
        }
        finally
        {
            if (!token.IsCancellationRequested) IsBusy = false;
        }
    }

    private async Task LoadTypesAsync(IWorkItemSource client, CancellationToken token)
    {
        try
        {
            foreach (var name in await client.ListTypesAsync(token))
                Types.Add(new TypeFilter(name, this));
        }
        catch (TrackerException)
        {
            // The type list is a convenience. Losing it leaves the filter empty, which means
            // "every type" - so the work item list itself still loads.
        }
    }

    [RelayCommand]
    private void OpenInBrowser()
    {
        // The address comes with the item rather than being built here, because only the source
        // that produced it knows its tracker's web address - which in both cases is not the API
        // address the item was fetched from.
        if (Selected?.Url is { } url) Browser.Open(url);
    }

    [RelayCommand]
    private void ClearFilters()
    {
        foreach (var type in Types) type.SetWithoutReloading(false);
        Search = "";
        ScopeIndex = 0;
        RecencyIndex = 0;
        OpenOnly = true;
        Reload();
    }

    public void OnSessionChanged()
    {
        Items.Clear();
        Types.Clear();
        OnPropertyChanged(nameof(QueryText));
        OnPropertyChanged(nameof(SourceName));
        Status = session.HasWorkItems ? "Loading…" : "Not connected.";
        if (session.HasWorkItems) _ = LoadAsync();
    }

    /// <summary>One checkable work item type in the filter list.</summary>
    public sealed partial class TypeFilter(string name, WorkItemsViewModel owner) : ObservableObject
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
