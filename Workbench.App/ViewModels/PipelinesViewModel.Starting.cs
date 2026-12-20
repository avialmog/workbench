using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Workbench.Core;

namespace Workbench.App.ViewModels;

/// <summary>The form that starts a pipeline.</summary>
public partial class PipelinesViewModel
{
    private CancellationTokenSource? readingLaunch;
    private PipelineLaunch? launch;

    /// <summary>Set while the form is being filled in from a run, so that its branch is not lost.</summary>
    private string? branchToStart;

    [ObservableProperty] public partial bool IsRunFormOpen { get; set; }
    [ObservableProperty] public partial DefinitionFilter? RunDefinition { get; set; }
    [ObservableProperty] public partial string RunBranch { get; set; } = "";
    [ObservableProperty] public partial FieldSet? RunFields { get; set; }

    /// <summary>Something to know before running: why the parameters are missing, or that there are none.</summary>
    [ObservableProperty] public partial string? RunNotice { get; set; }

    [ObservableProperty] public partial string? RunError { get; set; }
    [ObservableProperty] public partial bool IsRunBusy { get; set; }

    public bool CanStartRun => launch is not null && !IsRunBusy;

    partial void OnIsRunBusyChanged(bool value) => OnPropertyChanged(nameof(CanStartRun));

    /// <summary>Opens the form: on a run's own pipeline and branch, or with nothing chosen.</summary>
    [RelayCommand]
    private async Task OpenRunFormAsync(RunRow? like)
    {
        if (session.Pipelines is not { } client) return;

        IsRunFormOpen = true;
        RunError = null;
        if (Definitions.Count == 0) await LoadDefinitionsAsync(client, CancellationToken.None);
        if (like is null) return;

        branchToStart = like.Run.Branch;
        var definition = Definitions.FirstOrDefault(d => d.Id == like.Run.DefinitionId);
        if (definition is not null && ReferenceEquals(definition, RunDefinition))
            await ReadLaunchAsync(branchToStart);
        else
            RunDefinition = definition;
        branchToStart = null;
    }

    [RelayCommand]
    private void CloseRunForm()
    {
        readingLaunch?.Cancel();
        IsRunFormOpen = false;
        RunDefinition = null;
    }

    partial void OnRunDefinitionChanged(DefinitionFilter? value)
    {
        launch = null;
        RunFields = null;
        RunNotice = null;
        RunError = null;
        RunBranch = "";
        OnPropertyChanged(nameof(CanStartRun));
        if (value is not null) _ = ReadLaunchAsync(branchToStart);
    }

    /// <summary>Reads what the pipeline can be given, from the branch in the box.</summary>
    [RelayCommand]
    private Task ReadRunParametersAsync() => ReadLaunchAsync(RunBranch);

    private async Task ReadLaunchAsync(string? branch)
    {
        if (session.Pipelines is not { } client || RunDefinition is not { } definition) return;

        // Choosing another pipeline while this one is being read makes this answer the wrong one.
        readingLaunch?.Cancel();
        var reading = readingLaunch = new CancellationTokenSource();

        launch = null;
        RunFields = null;
        RunNotice = null;
        RunError = null;
        IsRunBusy = true;
        try
        {
            var read = await client.ReadLaunchAsync(definition.Id, branch, reading.Token);
            if (reading.IsCancellationRequested) return;

            launch = read;
            RunBranch = read.Branch;
            RunFields = new FieldSet(read.Parameters);
            RunNotice = read.Problem is { } problem ? Text.Format("runParametersUnread", problem)
                : read.Parameters.Count == 0 ? Text["runNoParameters"]
                : null;
        }
        catch (System.OperationCanceledException)
        {
        }
        catch (TrackerException error)
        {
            if (!reading.IsCancellationRequested) RunError = error.Message;
        }
        finally
        {
            if (ReferenceEquals(readingLaunch, reading)) IsRunBusy = false;
        }
    }

    [RelayCommand]
    private async Task StartRunAsync()
    {
        if (session.Pipelines is not { } client || launch is not { } ready || RunFields is not { } fields || IsRunBusy)
            return;

        // A YAML file on another branch can ask for other things. Starting it with the answers to
        // this one's questions would be a guess, so they are asked again first.
        var branch = RunBranch.Trim();
        if (ready.IsYaml && branch != ready.Branch)
        {
            await ReadLaunchAsync(branch);
            if (launch is not null) RunNotice = Text["runReadAgain"];
            return;
        }

        RunError = fields.Problem(changedOnly: false);
        if (RunError is not null) return;

        IsRunBusy = true;
        try
        {
            var run = await client.StartAsync(ready, branch, fields.Changes());
            CloseRunForm();
            Show([run, .. loaded.Select(row => row.Run).Where(r => r.Id != run.Id)]);
            Count();
            Selected = Runs.FirstOrDefault(r => r.Run.Id == run.Id);
            Status = Text.Format("runStarted", run.PipelineName, run.Number);
        }
        catch (TrackerException error)
        {
            RunError = error.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? $"{error.Message} {Text["runNeedsExecute"]}"
                : error.Message;
        }
        finally
        {
            IsRunBusy = false;
        }
    }
}
