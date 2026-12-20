using Workbench.App.ViewModels;
using Workbench.Core;

namespace Workbench.App.Tests;

public class SprintFilterTests
{
    private static Sprint S(string id, bool current = false) => new(id, "Sprint " + id, null, null, current);

    private static async Task<(WorkItemsViewModel List, Source Source)> Loaded(params Sprint[] sprints)
    {
        var source = new Source { Sprints = sprints };
        var list = new WorkItemsViewModel(new Session { WorkItems = source });
        await list.LoadAsync();
        return (list, source);
    }

    [Fact]
    public async Task ActiveSprintsAreOfferedOnlyWhenOneIsRunning()
    {
        var (none, _) = await Loaded(S("1"), S("2"));
        Assert.Equal(["Any sprint", "Sprint 1", "Sprint 2"], none.SprintNames);

        var (some, _) = await Loaded(S("1", current: true), S("2"));
        Assert.Equal(["Any sprint", "Active sprints", "Sprint 1 (active)", "Sprint 2"], some.SprintNames);
    }

    [Fact]
    public async Task ChoosingASprintRunsTheQueryForItAndActiveTakesEveryRunningOne()
    {
        var (list, source) = await Loaded(S("1", current: true), S("2"), S("3", current: true));

        list.SprintIndex = 3;
        await Task.Yield();
        Assert.Equal(["2"], source.Last!.Sprints);

        list.SprintIndex = 1;
        await Task.Yield();
        Assert.Equal(["1", "3"], source.Last!.Sprints);

        list.ClearFiltersCommand.Execute(null);
        Assert.Equal(0, list.SprintIndex);
        Assert.Empty(list.Query.Sprints);
    }

    [Fact]
    public async Task TheChoiceSurvivesTheListBeingRebuiltForAnotherLanguage()
    {
        var (list, _) = await Loaded(S("1", current: true), S("2"));
        list.SprintIndex = 3;

        Localization.Use(Language.Hebrew);
        try
        {
            Assert.Equal(3, list.SprintIndex);
            Assert.Equal(["2"], list.Query.Sprints);
        }
        finally
        {
            Localization.Use(Language.English);
        }
    }

    private sealed class Source : IWorkItemSource
    {
        public IReadOnlyList<Sprint> Sprints { get; init; } = [];
        public WorkItemQuery? Last { get; private set; }

        public Task<IReadOnlyList<Sprint>> ListSprintsAsync(CancellationToken ct) => Task.FromResult(Sprints);
        public Task<IReadOnlyList<WorkItem>> GetWorkItemsAsync(WorkItemQuery query, int maxItems, CancellationToken ct)
        {
            Last = query;
            return Task.FromResult<IReadOnlyList<WorkItem>>([]);
        }

        public string Name => "Fake";
        public string Render(WorkItemQuery query) => "";
        public Task<string> WhoAmIAsync(CancellationToken ct) => Task.FromResult("");
        public Task<IReadOnlyList<string>> ListTypesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(["Bug"]);
        public Task<IReadOnlyList<string>> ListStatesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(["New"]);
        public Task<IReadOnlyList<Person>> ListPeopleAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Person>>([]);
        public Task<IReadOnlyList<WorkItem>> RunQueryAsync(string query, int maxItems, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WorkItem>>([]);
        public Task<IReadOnlyList<string>> ListNewTypesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<WorkItemForm> NewAsync(string type, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkItem> CreateAsync(WorkItemForm form, IReadOnlyDictionary<string, string> values, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<WorkItemForm> OpenAsync(WorkItem item, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkItem> SaveAsync(WorkItemForm form, IReadOnlyDictionary<string, string> changes, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
