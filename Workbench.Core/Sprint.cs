namespace Workbench.Core;

/// <summary>
/// A sprint, as the sprint filter offers it.
/// </summary>
/// <param name="Id">
/// What the query is given: in Azure DevOps the iteration path, the same text as an item's
/// <c>System.IterationPath</c>; in Jira the sprint's number, because two boards can each have a
/// "Sprint 12" and JQL given a name would take both.
/// </param>
/// <param name="Name">What the list shows. In Azure DevOps the path below the project, so that two
/// teams' "Sprint 12" can be told apart.</param>
/// <param name="IsCurrent">Running now: in Jira the sprint is active, in Azure DevOps today falls
/// within its dates. More than one can be: a project with several teams has one each, and a Jira
/// board keeps a sprint active until someone completes it.</param>
public sealed record Sprint(
    string Id, string Name, DateTimeOffset? Start, DateTimeOffset? Finish, bool IsCurrent)
{
    /// <summary>
    /// Current first, then the ones to come from the nearest, then the finished from the latest,
    /// and those without dates last by name: the order in which people look for one.
    /// </summary>
    public static IReadOnlyList<Sprint> InOrder(IEnumerable<Sprint> sprints, DateTimeOffset now) =>
    [
        .. sprints
            .DistinctBy(s => s.Id)
            .OrderBy(s => s.IsCurrent ? 0 : s.Start > now ? 1 : s.Start is null ? 3 : 2)
            .ThenBy(s => s.Start > now ? s.Start : null)
            .ThenByDescending(s => s.Start)
            .ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
    ];
}
