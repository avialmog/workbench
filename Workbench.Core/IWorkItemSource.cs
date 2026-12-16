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

    Task<IReadOnlyList<WorkItem>> GetWorkItemsAsync(
        WorkItemQuery query, int maxItems, CancellationToken ct = default);

    /// <summary>The project's own item types, for the type filter.</summary>
    Task<IReadOnlyList<string>> ListTypesAsync(CancellationToken ct = default);

    /// <summary>
    /// Who the stored credential belongs to. Used to check a connection before saving it, so
    /// that a machine is never left configured with a token that does not work.
    /// </summary>
    Task<string> WhoAmIAsync(CancellationToken ct = default);
}
