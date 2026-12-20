namespace Workbench.Core;

/// <summary>
/// Someone work can be assigned to. <paramref name="Id"/> is what the tracker tells people apart
/// by - an account id in Jira, a sign-in name in Azure DevOps - and is what goes into a query.
/// </summary>
public sealed record Person(string Id, string Name)
{
    internal static IReadOnlyList<Person> InOrder(IEnumerable<Person> people) =>
    [
        .. people.Where(p => p.Id.Length > 0 && p.Name.Length > 0)
            .DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
    ];
}
