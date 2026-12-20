using System.Net;
using Workbench.App.ViewModels;
using Workbench.Core;

namespace Workbench.App.Tests;

public class EditFormTests
{
    private static WorkItem Item(int id) => new()
    {
        Id = id, Key = $"FAB-{id}", Type = "Bug", Title = $"Title {id}", State = "New",
        AssignedTo = "Dana Levi", Reporter = "Noa Cohen", IsOpen = true,
    };

    private static (WorkItemsViewModel List, FakeSource Source) Open()
    {
        var source = new FakeSource();
        var list = new WorkItemsViewModel(new Session { WorkItems = source });
        list.Show([Item(1), Item(2), Item(3)]);
        return (list, source);
    }

    private static async Task<(WorkItemRow Row, FieldSet Fields)> Expand(WorkItemsViewModel list, int index)
    {
        var row = list.Items[index];
        await row.ToggleAsync();
        return (row, row.Editor!.Fields!);
    }

    [Fact]
    public async Task SeveralRowsAreOpenAtOnceAndEachSavesOnlyItsOwnChanges()
    {
        var (list, source) = Open();
        var (one, first) = await Expand(list, 0);
        var (two, second) = await Expand(list, 1);

        first["System.Title"].Value = "First";
        second["System.State"].Choice = second["System.State"].Options.Single(o => o.Id == "Done");
        Assert.True(one.IsOpen && two.IsOpen && one.IsDirty && two.IsDirty);

        await two.Editor!.SaveAsync();

        Assert.Equal([(2, "System.State", "Done")], source.Saved);
        Assert.Equal("Done", two.Item.State);
        Assert.False(two.IsDirty);
        Assert.NotNull(two.Editor.Note);
        Assert.Equal("First", one.Editor!.Fields!["System.Title"].Value);
        Assert.True(one.IsDirty);
    }

    [Fact]
    public async Task ARefreshKeepsOpenRowsAndNeverDropsUnsavedOnes()
    {
        var (list, _) = Open();
        var (one, fields) = await Expand(list, 0);
        var (two, _) = await Expand(list, 1);
        fields["System.Title"].Value = "Typed";

        list.Show([Item(2), Item(4)]);

        Assert.Equal([1, 2, 4], list.Items.Select(r => r.Item.Id).Order());
        Assert.Contains(one, list.Items);
        Assert.Same(two, list.Items.Single(r => r.Item.Id == 2));
        Assert.True(two.IsOpen);
    }

    [Fact]
    public async Task ClosingARowKeepsWhatWasTyped()
    {
        var (list, _) = Open();
        var (row, fields) = await Expand(list, 0);
        fields["System.Title"].Value = "Typed";

        await row.ToggleAsync();
        Assert.Null(row.Shown);
        await row.ToggleAsync();

        Assert.Equal("Typed", row.Shown!.Fields!["System.Title"].Value);
    }

    [Fact]
    public async Task NothingChangedOrSomethingWrongSendsNothing()
    {
        var (list, source) = Open();
        var (row, fields) = await Expand(list, 0);
        await row.Editor!.SaveAsync();
        Assert.Null(row.Editor.Error);

        fields["System.Title"].Value = "  ";
        await row.Editor.SaveAsync();
        Assert.Contains("Title", row.Editor.Error);

        fields["System.Title"].Value = "Title 1";
        fields["Effort"].Value = "lots";
        await row.Editor.SaveAsync();
        Assert.Contains("Effort", row.Editor.Error);
        Assert.Empty(source.Saved);
    }

    [Fact]
    public async Task ARefusedSaveKeepsTheFormAndExplainsAReadOnlyToken()
    {
        var (list, source) = Open();
        source.Refusal = new TrackerException("403: no", HttpStatusCode.Forbidden);
        var (row, fields) = await Expand(list, 0);
        fields["System.Title"].Value = "Typed";
        await row.Editor!.SaveAsync();

        Assert.Equal("Typed", row.Editor.Fields!["System.Title"].Value);
        Assert.Contains(Localization.Strings["editNeedsWrite"], row.Editor.Error);
        Assert.False(row.Editor.IsBusy);
    }

    [Fact]
    public void AListThatIsClearedByItsBoxBeingReusedKeepsTheChoice()
    {
        var field = new FieldEdit(new("s", "State", FieldKind.Choice, "b") { Options = [new("a", "A"), new("b", "B")] });
        field.Choice = null;
        Assert.Equal("b", field.Current);
        Assert.False(field.IsChanged);
    }

    [Fact]
    public async Task PeopleAreOfferedInTheFormAndTheFilter()
    {
        var (list, source) = Open();
        source.People = [new("a1", "Avi Example"), new("a2", "Dana Levi")];
        await list.LoadAsync();
        list.Show([Item(1)]);

        Assert.Equal("Avi Example", list.ScopeNames[3]);
        list.ScopeIndex = 3;
        Assert.Equal("a1", list.Query.AssignedTo);
        list.ScopeIndex = 2;
        Assert.Null(list.Query.AssignedTo);

        // The project's people, and the reporter, who is only in the rows.
        list.Show([Item(1)]);
        var (_, fields) = await Expand(list, 0);
        Assert.Equal(["Avi Example", "Dana Levi", "Noa Cohen"], fields["System.AssignedTo"].People);
    }

    [Fact]
    public async Task ANewItemKeepsWhatWasTypedWhenItsTypeChangesAndArrivesInTheList()
    {
        var (list, source) = Open();
        await list.OpenNewCommand.ExecuteAsync(null);
        list.NewType = "Task";
        await list.CreateCommand.ExecuteAsync(null);
        Assert.Contains("Title", list.NewError);
        Assert.Equal(0, source.Made);

        list.NewFields!["System.Title"].Value = "Made";
        list.NewType = "Bug";
        Assert.Equal("Made", list.NewFields!["System.Title"].Value);
        await list.CreateCommand.ExecuteAsync(null);

        Assert.Equal(1, source.Made);
        Assert.False(list.IsNewOpen);
        Assert.Equal(("Made", "Bug"), (list.Selected!.Item.Title, list.Selected.Item.Type));
        Assert.Equal(4, list.Items.Count);
    }

    private sealed class FakeSource : IWorkItemSource
    {
        public int Made { get; private set; }
        public Task<IReadOnlyList<string>> ListNewTypesAsync(CancellationToken ct) => Names("Bug", "Task");
        public Task<WorkItemForm> NewAsync(string type, CancellationToken ct) => OpenAsync(Item(0) with { Type = type, Title = "" }, ct);
        public Task<WorkItem> CreateAsync(WorkItemForm form, IReadOnlyDictionary<string, string> values, CancellationToken ct)
        {
            Made++;
            return Task.FromResult(form.Item with { Id = 99, Key = "FAB-99", Title = values["System.Title"] });
        }

        public List<(int Id, string Field, string Value)> Saved { get; } = [];
        public TrackerException? Refusal { get; set; }
        public IReadOnlyList<Person> People { get; set; } = [];

        public string Name => "Fake";
        public string Render(WorkItemQuery query) => "";
        public Task<string> WhoAmIAsync(CancellationToken ct) => Task.FromResult("");
        public Task<IReadOnlyList<string>> ListTypesAsync(CancellationToken ct) => Names();
        public Task<IReadOnlyList<string>> ListStatesAsync(CancellationToken ct) => Names();
        public Task<IReadOnlyList<Person>> ListPeopleAsync(CancellationToken ct) => Task.FromResult(People);
        public Task<IReadOnlyList<WorkItem>> GetWorkItemsAsync(WorkItemQuery query, int maxItems, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WorkItem>>([]);
        public Task<IReadOnlyList<WorkItem>> RunQueryAsync(string query, int maxItems, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WorkItem>>([]);

        public Task<WorkItemForm> OpenAsync(WorkItem item, CancellationToken ct) => Task.FromResult(new WorkItemForm(item,
        [
            new("System.Title", "Title", FieldKind.Text, item.Title) { Required = true },
            new("System.State", "State", FieldKind.Choice, item.State) { Options = [new("New", "New"), new("Done", "Done")] },
            new("System.AssignedTo", "Assigned To", FieldKind.Person, item.AssignedTo),
            new("Effort", "Effort", FieldKind.Number),
        ], "1"));

        public Task<WorkItem> SaveAsync(WorkItemForm form, IReadOnlyDictionary<string, string> changes, CancellationToken ct)
        {
            if (Refusal is not null) return Task.FromException<WorkItem>(Refusal);
            Saved.AddRange(changes.Select(c => (form.Item.Id, c.Key, c.Value)));
            return Task.FromResult(form.Item with
            {
                Title = changes.GetValueOrDefault("System.Title", form.Item.Title),
                State = changes.GetValueOrDefault("System.State", form.Item.State),
            });
        }

        private static Task<IReadOnlyList<string>> Names(params string[] names) =>
            Task.FromResult<IReadOnlyList<string>>(names);
    }
}
