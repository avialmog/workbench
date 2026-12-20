using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Workbench.Core;

namespace Workbench.App.ViewModels;

/// <summary>The form that makes a new work item.</summary>
public partial class WorkItemsViewModel
{
    private CancellationTokenSource? readingNew;
    private WorkItemForm? newForm;

    /// <summary>What can be made, which is not everything that can be listed.</summary>
    public ObservableCollection<string> NewTypes { get; } = [];

    [ObservableProperty] public partial bool IsNewOpen { get; set; }
    [ObservableProperty] public partial string? NewType { get; set; }
    [ObservableProperty] public partial FieldSet? NewFields { get; set; }
    [ObservableProperty] public partial string? NewError { get; set; }
    [ObservableProperty] public partial bool IsNewBusy { get; set; }

    public bool CanCreate => newForm is not null && !IsNewBusy;

    partial void OnIsNewBusyChanged(bool value) => OnPropertyChanged(nameof(CanCreate));

    [RelayCommand]
    private async Task OpenNewAsync()
    {
        if (session.WorkItems is not { } client) return;

        IsNewOpen = true;
        if (NewTypes.Count > 0) return;

        NewError = null;
        IsNewBusy = true;
        try
        {
            var types = await client.ListNewTypesAsync();
            if (!ReferenceEquals(client, session.WorkItems)) return;
            NewTypes.Clear();
            foreach (var type in types) NewTypes.Add(type);
        }
        catch (TrackerException error)
        {
            NewError = error.Message;
        }
        finally
        {
            IsNewBusy = false;
        }
    }

    [RelayCommand]
    private void CloseNew()
    {
        readingNew?.Cancel();
        IsNewOpen = false;
        NewType = null;
        newForm = null;
        NewFields = null;
        NewError = null;
    }

    partial void OnNewTypeChanged(string? value)
    {
        if (value is not null) _ = ReadNewAsync(value);
    }

    private async Task ReadNewAsync(string type)
    {
        if (session.WorkItems is not { } client) return;

        readingNew?.Cancel();
        var reading = readingNew = new CancellationTokenSource();
        var typed = NewFields;

        newForm = null;
        NewError = null;
        IsNewBusy = true;
        try
        {
            var form = await client.NewAsync(type, reading.Token);
            if (reading.IsCancellationRequested) return;

            var fields = new FieldSet(form.Fields, Names());
            // Finding out half way through that this is a bug and not a task should not cost the
            // title and the description.
            if (typed is not null) fields.TakeTyped(typed);
            newForm = form;
            NewFields = fields;
        }
        catch (OperationCanceledException)
        {
        }
        catch (TrackerException error)
        {
            if (!reading.IsCancellationRequested) NewError = error.Message;
        }
        finally
        {
            if (ReferenceEquals(readingNew, reading)) IsNewBusy = false;
        }
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (session.WorkItems is not { } client || newForm is not { } form || NewFields is not { } fields || IsNewBusy)
            return;

        NewError = fields.Problem(changedOnly: false);
        if (NewError is not null) return;

        IsNewBusy = true;
        try
        {
            var made = await client.CreateAsync(form, fields.Changes());
            if (!ReferenceEquals(client, session.WorkItems)) return;

            CloseNew();
            // Shown whether or not it fits the filters, so that it is seen to have been made.
            Find = "";
            Show([made, .. loaded.Select(row => row.Item).Where(item => item.Id != made.Id)]);
            Selected = Items.FirstOrDefault(row => row.Item.Id == made.Id);
            Status = Text.Format("newMade", made.Key);
        }
        catch (TrackerException error)
        {
            NewError = error.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? $"{error.Message} {Text["editNeedsWrite"]}"
                : error.Message;
        }
        finally
        {
            IsNewBusy = false;
        }
    }
}
