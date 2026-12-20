using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Workbench.Core;

namespace Workbench.App.ViewModels;

/// <summary>The sprint filter.</summary>
public partial class WorkItemsViewModel
{
    private IReadOnlyList<Sprint> sprints = [];
    private bool askedForSprints;
    private bool renewingSprints;

    /// <summary>What is chosen, kept apart from the index, which moves when the list is replaced.</summary>
    private string chosenSprint = AnySprint;

    private const string AnySprint = "";
    private const string CurrentSprint = "\u0001current";

    /// <summary>
    /// "Current sprint" is offered only when one is known to be running: with none, it would
    /// filter by nothing and look as if it had worked.
    /// </summary>
    private IReadOnlyList<string> SprintKeys =>
    [
        AnySprint,
        .. sprints.Any(s => s.IsCurrent) ? new[] { CurrentSprint } : [],
        .. sprints.Select(s => s.Id),
    ];

    public string[] SprintNames =>
    [
        Text["sprintAny"],
        .. sprints.Any(s => s.IsCurrent) ? new[] { Text["sprintCurrent"] } : [],
        .. sprints.Select(s => s.IsCurrent ? Text.Format("sprintRunning", s.Name) : s.Name),
    ];

    [ObservableProperty] public partial int SprintIndex { get; set; }

    partial void OnSprintIndexChanged(int value)
    {
        if (renewingSprints || value < 0) return;
        chosenSprint = SprintKeys.ElementAtOrDefault(value) ?? AnySprint;
        Reload();
    }

    /// <summary>The ids to filter by: none for any sprint, every running one for the current.</summary>
    private IReadOnlyList<string> ChosenSprints => chosenSprint switch
    {
        AnySprint => [],
        CurrentSprint => [.. sprints.Where(s => s.IsCurrent).Select(s => s.Id)],
        var id => [id],
    };

    /// <summary>Alongside the rows rather than before them: on Jira it is a request per board.</summary>
    private async Task LoadSprintsAsync(IWorkItemSource client)
    {
        askedForSprints = true;
        try
        {
            var found = await client.ListSprintsAsync();
            if (!ReferenceEquals(client, session.WorkItems)) return;
            sprints = found;
            RenewSprints();
        }
        catch (TrackerException)
        {
            // Costs the filter its sprints. "Any sprint" is still there, and is what it was.
        }
    }

    /// <summary>
    /// Puts the choice back after the list is replaced, without running the query: nothing the
    /// person asked for has changed. A sprint no longer offered falls back to any sprint.
    /// </summary>
    private void RenewSprints()
    {
        renewingSprints = true;
        try
        {
            OnPropertyChanged(nameof(SprintNames));
            var index = SprintKeys.ToList().IndexOf(chosenSprint);
            if (index < 0) chosenSprint = AnySprint;
            SprintIndex = Math.Max(0, index);
        }
        finally
        {
            renewingSprints = false;
        }

        OnPropertyChanged(nameof(QueryText));
    }

    private void ForgetSprints()
    {
        askedForSprints = false;
        sprints = [];
        chosenSprint = AnySprint;
        RenewSprints();
    }
}
