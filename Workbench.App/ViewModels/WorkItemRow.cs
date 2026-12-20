using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Workbench.Core;

namespace Workbench.App.ViewModels;

/// <summary>
/// A work item as the list shows it: one line, and under it, once opened, all of its fields. Each
/// row has its own form, so any number can be open and half edited at the same time.
/// </summary>
public sealed partial class WorkItemRow(
    WorkItem item, Func<IWorkItemSource?> source, Func<IReadOnlyList<string>> people) : ObservableObject
{
    [ObservableProperty] public partial WorkItem Item { get; set; } = item;

    [ObservableProperty] public partial bool IsOpen { get; set; }

    /// <summary>Kept when the row is closed, so that closing one never throws away what was typed.</summary>
    [ObservableProperty] public partial ItemEditor? Editor { get; set; }

    /// <summary>What to draw under the line: nothing at all for a row that is closed.</summary>
    public ItemEditor? Shown => IsOpen ? Editor : null;

    public string Glyph => IsOpen ? "−" : "+";

    public bool IsDirty => Editor?.Fields?.IsDirty == true;

    partial void OnIsOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(Shown));
        OnPropertyChanged(nameof(Glyph));
    }

    partial void OnEditorChanged(ItemEditor? value) => OnPropertyChanged(nameof(Shown));

    internal void NoteDirty() => OnPropertyChanged(nameof(IsDirty));

    // Concurrent, so that a row can be closed again while it is still being read.
    [RelayCommand(AllowConcurrentExecutions = true)]
    public Task ToggleAsync()
    {
        IsOpen = !IsOpen;
        if (!IsOpen || IsDirty || Editor?.IsBusy == true) return Task.CompletedTask;

        // Read every time it is opened: the line above may be minutes old.
        Editor ??= new ItemEditor(this, source, people);
        return Editor.ReadAsync();
    }
}

/// <summary>The open part of a row.</summary>
public sealed partial class ItemEditor(
    WorkItemRow row, Func<IWorkItemSource?> source, Func<IReadOnlyList<string>> people) : ObservableObject
{
    private WorkItemForm? form;

    [ObservableProperty] public partial FieldSet? Fields { get; set; }

    /// <summary>Reading or saving. The form is switched off meanwhile.</summary>
    [ObservableProperty] public partial bool IsBusy { get; set; }

    [ObservableProperty] public partial string? Error { get; set; }

    /// <summary>"Saved", until something is changed again.</summary>
    [ObservableProperty] public partial string? Note { get; set; }

    public bool IsDirty => Fields?.IsDirty == true;

    partial void OnFieldsChanged(FieldSet? value)
    {
        if (value is not null)
            value.PropertyChanged += (_, _) =>
            {
                Note = null;
                NoteDirty();
            };
        NoteDirty();
    }

    private void NoteDirty()
    {
        OnPropertyChanged(nameof(IsDirty));
        row.NoteDirty();
    }

    /// <summary>Reads the item as it is now, which is also how changes are discarded.</summary>
    [RelayCommand]
    public async Task ReadAsync()
    {
        if (source() is not { } client || IsBusy) return;

        IsBusy = true;
        Error = null;
        Note = null;
        try
        {
            form = await client.OpenAsync(row.Item);
            Fields = new FieldSet(form.Fields, people());
            row.Item = form.Item;
        }
        catch (TrackerException error)
        {
            Error = error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        if (source() is not { } client || form is null || Fields is null || IsBusy) return;

        Error = Fields.Problem(changedOnly: true);
        if (Error is not null || !Fields.IsDirty) return;

        IsBusy = true;
        try
        {
            row.Item = await client.SaveAsync(form, Fields.Changes());
        }
        catch (TrackerException error)
        {
            // What was typed stays where it is.
            Error = error.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? $"{error.Message} {Localization.Strings["editNeedsWrite"]}"
                : error.Message;
            return;
        }
        finally
        {
            IsBusy = false;
        }

        // Read again for the next edit, which has to start from what this one left: its version,
        // and the states that can follow the new one. The old form goes first, so that if this
        // fails the saved changes are not still there looking unsaved.
        Fields = null;
        await ReadAsync();
        Note = Localization.Strings.Format("editSaved", row.Item.Key);
    }
}
