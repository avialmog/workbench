namespace Workbench.Core;

/// <summary>
/// A tracker the work items list can read from.
///
/// The filters above the list are the same whichever tracker is behind it - whose, open only,
/// changed within, type, title contains - so <see cref="WorkItemQuery"/> is shared and each
/// source renders it into its own query language. That is the whole of the abstraction: one set
/// of questions, two translations, and no pretence that a Jira issue and an Azure DevOps work
/// item are the same object.
/// </summary>
public interface IWorkItemSource
{
    /// <summary>What to call this source in the interface: "Azure DevOps", "Jira".</summary>
    string Name { get; }

    /// <summary>
    /// The query as this tracker will receive it - WIQL or JQL. Shown under the filters, because
    /// when a list comes back empty the first useful question is what was actually asked.
    /// </summary>
    string Render(WorkItemQuery query);

    /// <summary>
    /// Anything worth looking up once before the first query. Nothing depends on it: a source that
    /// was not prepared, or could not be, still answers, with less in a column.
    /// </summary>
    Task PrepareAsync(CancellationToken ct = default) => Task.CompletedTask;

    Task<IReadOnlyList<WorkItem>> GetWorkItemsAsync(
        WorkItemQuery query, int maxItems, CancellationToken ct = default);

    /// <summary>
    /// Runs a query the person wrote, in this tracker's own language, and answers in the order it
    /// asked for. A mistake in it comes back as the server's own message.
    /// </summary>
    Task<IReadOnlyList<WorkItem>> RunQueryAsync(
        string query, int maxItems, CancellationToken ct = default);

    /// <summary>Reads everything about one item that can be shown on a form, as it stands now.</summary>
    Task<WorkItemForm> OpenAsync(WorkItem item, CancellationToken ct = default);

    /// <summary>
    /// Writes the changed fields, by id, and answers with the item as it now stands. Fields that
    /// are not in <paramref name="changes"/> are not sent at all, and nothing is written if the
    /// item has changed since the form was opened.
    /// </summary>
    Task<WorkItem> SaveAsync(
        WorkItemForm form, IReadOnlyDictionary<string, string> changes, CancellationToken ct = default);

    /// <summary>The types a new item can be. Not every type in the project is for people to make.</summary>
    Task<IReadOnlyList<string>> ListNewTypesAsync(CancellationToken ct = default);

    /// <summary>An empty form for a new item, with whatever the tracker would fill in by itself.</summary>
    Task<WorkItemForm> NewAsync(string type, CancellationToken ct = default);

    /// <summary>Creates the item. Sent once and never retried, because twice is two items.</summary>
    Task<WorkItem> CreateAsync(
        WorkItemForm form, IReadOnlyDictionary<string, string> values, CancellationToken ct = default);

    /// <summary>Every state the project's item types can be in, for the state filter.</summary>
    Task<IReadOnlyList<string>> ListStatesAsync(CancellationToken ct = default);

    /// <summary>The project's own item types, for the type filter.</summary>
    Task<IReadOnlyList<string>> ListTypesAsync(CancellationToken ct = default);

    /// <summary>The people who can be given work in the project, by name.</summary>
    Task<IReadOnlyList<Person>> ListPeopleAsync(CancellationToken ct = default);

    /// <summary>
    /// The sprints for the sprint filter, current first. Empty where the tracker has none to
    /// offer, which leaves the filter at "any sprint" rather than failing the list.
    /// </summary>
    Task<IReadOnlyList<Sprint>> ListSprintsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Sprint>>([]);

    /// <summary>
    /// Who the stored credential belongs to. Used to check a connection before saving it, so
    /// that a machine is never left configured with a token that does not work.
    /// </summary>
    Task<string> WhoAmIAsync(CancellationToken ct = default);
}
