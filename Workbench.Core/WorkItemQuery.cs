using System.Text;

namespace Workbench.Core;

public enum WorkItemScope
{
    /// <summary>Assigned to whoever owns the token.</summary>
    AssignedToMe,

    /// <summary>Opened by whoever owns the token, whoever is working on it now.</summary>
    CreatedByMe,

    /// <summary>Everything in the project, which on a real project is a lot.</summary>
    Everyone,
}

/// <summary>
/// Builds the WIQL for the work item list. Kept apart from the HTTP client and free of any
/// dependency on it, because a query string is the one part of this program that can be checked
/// completely without a server: the text either says what it should or it does not.
/// </summary>
public sealed record WorkItemQuery
{
    public WorkItemScope Scope { get; init; } = WorkItemScope.AssignedToMe;

    /// <summary>
    /// Hide work items in a terminal state. The terminal states differ between process
    /// templates - Agile closes items as "Closed", Scrum as "Done", Basic as "Done" as well - so
    /// the query names all of them rather than guessing which template the project uses.
    /// </summary>
    public bool OpenOnly { get; init; } = true;

    /// <summary>
    /// Restrict to these work item types, or every type when empty. The names are the project's
    /// own ("Bug", "User Story", "Product Backlog Item"), so nothing is hard-coded.
    /// </summary>
    public IReadOnlyList<string> Types { get; init; } = [];

    /// <summary>Only items touched within this many days, or every item when null.</summary>
    public int? ChangedWithinDays { get; init; }

    /// <summary>
    /// Free text matched against the title. WIQL has no parameters, so the value is escaped by
    /// doubling single quotes - see <see cref="Literal"/>.
    /// </summary>
    public string TitleContains { get; init; } = "";

    /// <summary>
    /// The states Azure DevOps' own templates use to mean "no longer being worked on". A project
    /// with a custom process may add others; those items will show as open, which errs towards
    /// showing too much rather than hiding something.
    /// </summary>
    public static readonly string[] TerminalStates = ["Closed", "Done", "Removed", "Resolved"];

    public string ToWiql()
    {
        var where = new List<string> { "[System.TeamProject] = @project" };

        where.Add(Scope switch
        {
            WorkItemScope.AssignedToMe => "[System.AssignedTo] = @me",
            WorkItemScope.CreatedByMe => "[System.CreatedBy] = @me",
            _ => "",
        });
        where.RemoveAll(string.IsNullOrEmpty);

        if (OpenOnly)
            where.Add($"[System.State] NOT IN ({string.Join(", ", TerminalStates.Select(Literal))})");

        if (Types.Count > 0)
            where.Add($"[System.WorkItemType] IN ({string.Join(", ", Types.Select(Literal))})");

        if (ChangedWithinDays is { } days)
            where.Add($"[System.ChangedDate] >= @today - {days}");

        if (!string.IsNullOrWhiteSpace(TitleContains))
            where.Add($"[System.Title] CONTAINS {Literal(TitleContains.Trim())}");

        var sql = new StringBuilder("SELECT [System.Id] FROM WorkItems WHERE ");
        sql.Append(string.Join(" AND ", where));
        sql.Append(" ORDER BY [System.ChangedDate] DESC");
        return sql.ToString();
    }

    /// <summary>
    /// WIQL takes no bound parameters, so a value that reaches it has to be escaped in the text.
    /// The only escape the grammar has is a doubled single quote; there is no backslash form, and
    /// inventing one would silently change the search term.
    /// </summary>
    internal static string Literal(string value) => $"'{value.Replace("'", "''")}'";

    /// <summary>
    /// The fields the list displays. Asked for by name because the default response carries every
    /// field the work item has, which for a mature project is a few hundred of them per item.
    /// </summary>
    public static readonly string[] Fields =
    [
        "System.Id",
        "System.WorkItemType",
        "System.Title",
        "System.State",
        "System.AssignedTo",
        "System.ChangedDate",
        "System.CreatedDate",
        "System.IterationPath",
        "System.Tags",
        "Microsoft.VSTS.Common.Priority",
    ];
}
