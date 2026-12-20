using System.Globalization;
using System.Text;

namespace Workbench.Core;

public enum WorkItemScope
{
    /// <summary>Assigned to whoever owns the credential.</summary>
    AssignedToMe,

    /// <summary>Opened by whoever owns the credential, whoever is working on it now.</summary>
    CreatedByMe,

    /// <summary>Everything in the project, which on a real project is a lot.</summary>
    Everyone,
}

/// <summary>
/// The filters above the work item list, kept apart from any client and free of any dependency on
/// one. A query is rendered into WIQL for Azure DevOps or JQL for Jira; both renderings are pure
/// functions of this record, which is the one part of the program that can be checked completely
/// without a server - the text either says what it should or it does not.
/// </summary>
public sealed record WorkItemQuery
{
    public WorkItemScope Scope { get; init; } = WorkItemScope.AssignedToMe;

    /// <summary>
    /// Assigned to this person rather than to whoever <see cref="Scope"/> says, or null. This is
    /// <see cref="Person.Id"/>, not a name, because two people can have the same one.
    /// </summary>
    public string? AssignedTo { get; init; }

    /// <summary>Hide work items that are finished.</summary>
    public bool OpenOnly { get; init; } = true;

    /// <summary>
    /// Restrict to these item types, or every type when empty. The names are the project's own
    /// ("Bug", "User Story", "Story", "Sub-task"), so nothing is hard-coded.
    /// </summary>
    public IReadOnlyList<string> Types { get; init; } = [];

    /// <summary>
    /// Restrict to these states, or leave it to <see cref="OpenOnly"/> when empty. A state named
    /// here wins over OpenOnly, since asking for Closed and for open items is asking for nothing.
    /// </summary>
    public IReadOnlyList<string> States { get; init; } = [];

    /// <summary>
    /// Restrict to these sprints, or any sprint when empty: <see cref="Sprint.Id"/>, so an
    /// iteration path for Azure DevOps and a sprint number for Jira. More than one when the
    /// current sprint is asked for and several teams have one running.
    /// </summary>
    public IReadOnlyList<string> Sprints { get; init; } = [];

    /// <summary>Only items touched within this many days, or every item when null.</summary>
    public int? ChangedWithinDays { get; init; }

    /// <summary>Free text matched against the title.</summary>
    public string TitleContains { get; init; } = "";

    /// <summary>
    /// The states Azure DevOps' stock process templates use to mean "no longer being worked on".
    /// Agile closes items as Closed, Scrum as Done, and Resolved is Agile's second-to-last state
    /// that most teams treat as finished. A project with a custom process may add others; those
    /// items will show as open, which errs towards showing too much rather than hiding something.
    ///
    /// Jira needs no such list: its statuses carry a category, so the API states the fact rather
    /// than leaving it to be recognised from a name.
    /// </summary>
    public static readonly string[] TerminalStates = ["Closed", "Done", "Removed", "Resolved"];

    // ---- Azure DevOps -----------------------------------------------------------------------

    public string ToWiql()
    {
        var where = new List<string> { "[System.TeamProject] = @project" };

        var identity = Scope switch
        {
            _ when AssignedTo is { } person => $"[System.AssignedTo] = {WiqlLiteral(person)}",
            WorkItemScope.AssignedToMe => "[System.AssignedTo] = @me",
            WorkItemScope.CreatedByMe => "[System.CreatedBy] = @me",
            _ => "",
        };
        if (identity.Length > 0) where.Add(identity);

        if (States.Count > 0)
            where.Add($"[System.State] IN ({string.Join(", ", States.Select(WiqlLiteral))})");
        else if (OpenOnly)
            where.Add($"[System.State] NOT IN ({string.Join(", ", TerminalStates.Select(WiqlLiteral))})");

        if (Types.Count > 0)
            where.Add($"[System.WorkItemType] IN ({string.Join(", ", Types.Select(WiqlLiteral))})");

        // UNDER rather than =, so that a release takes the sprints inside it, as Azure DevOps'
        // own queries do. Bracketed, because the ORs would otherwise bind with the ANDs around.
        if (Sprints.Count > 0)
            where.Add($"({string.Join(" OR ", Sprints.Select(s => $"[System.IterationPath] UNDER {WiqlLiteral(s)}"))})");

        if (ChangedWithinDays is { } days)
            where.Add($"[System.ChangedDate] >= @today - {days.ToString(CultureInfo.InvariantCulture)}");

        if (!string.IsNullOrWhiteSpace(TitleContains))
            where.Add($"[System.Title] CONTAINS {WiqlLiteral(TitleContains.Trim())}");

        var sql = new StringBuilder("SELECT [System.Id] FROM WorkItems WHERE ");
        sql.Append(string.Join(" AND ", where));
        sql.Append(" ORDER BY [System.ChangedDate] DESC");
        return sql.ToString();
    }

    /// <summary>
    /// WIQL takes no bound parameters, so a value that reaches it has to be escaped in the text.
    /// A doubled single quote is the only escape the grammar has; there is no backslash form, and
    /// inventing one would silently change the search term.
    /// </summary>
    internal static string WiqlLiteral(string value) => $"'{value.Replace("'", "''")}'";

    /// <summary>
    /// The Azure DevOps fields the list displays. Asked for by name because the default response
    /// carries every field the work item has, which for a mature project is a few hundred per
    /// item.
    /// </summary>
    public static readonly string[] AzureFields =
    [
        "System.Id",
        "System.WorkItemType",
        "System.Title",
        "System.State",
        "System.AssignedTo",
        "System.CreatedBy",
        "System.ChangedDate",
        "System.CreatedDate",
        "System.IterationPath",
        "System.Tags",
        "Microsoft.VSTS.Common.Priority",
    ];

    // ---- Jira -------------------------------------------------------------------------------

    /// <summary>
    /// The same filters as JQL. <paramref name="projectKey"/> is the Jira project, which in Azure
    /// DevOps arrives through the URL instead and so has no place in the WIQL above.
    /// </summary>
    public string ToJql(string projectKey)
    {
        var where = new List<string>();

        if (!string.IsNullOrWhiteSpace(projectKey))
            where.Add($"project = {JqlLiteral(projectKey.Trim())}");

        var identity = Scope switch
        {
            _ when AssignedTo is { } person => $"assignee = {JqlLiteral(person)}",
            // currentUser() rather than an account id: the server resolves it from the credential
            // the request was made with, so nothing here has to know who that is.
            WorkItemScope.AssignedToMe => "assignee = currentUser()",
            WorkItemScope.CreatedByMe => "reporter = currentUser()",
            _ => "",
        };
        if (identity.Length > 0) where.Add(identity);

        // statusCategory, not a list of status names. Every Jira workflow is different and a
        // project can rename every status it has, but the three categories are fixed, and "not
        // in the Done category" is exactly the question being asked.
        if (States.Count > 0)
            where.Add($"status in ({string.Join(", ", States.Select(JqlLiteral))})");
        else if (OpenOnly)
            where.Add("statusCategory != Done");

        if (Types.Count > 0)
            where.Add($"issuetype in ({string.Join(", ", Types.Select(JqlLiteral))})");

        // By number: a name would also match another board's sprint of the same name. Anything
        // that is not a number is quoted, so it can only ever be a value.
        if (Sprints.Count > 0)
            where.Add($"sprint in ({string.Join(", ", Sprints.Select(s => s.All(char.IsAsciiDigit) && s.Length > 0 ? s : JqlLiteral(s)))})");

        if (ChangedWithinDays is { } days)
            where.Add($"updated >= -{days.ToString(CultureInfo.InvariantCulture)}d");

        if (!string.IsNullOrWhiteSpace(TitleContains))
            where.Add($"summary ~ {JqlLiteral(TitleContains.Trim())}");

        var jql = new StringBuilder();
        if (where.Count > 0) jql.Append(string.Join(" AND ", where)).Append(' ');
        jql.Append("ORDER BY updated DESC");
        return jql.ToString();
    }

    /// <summary>
    /// JQL escapes the other way round from WIQL: a backslash, not a doubled quote. Both the
    /// quote and the backslash itself need one, and the backslash has to be dealt with first or
    /// the escape added for the quote gets escaped in turn.
    /// </summary>
    internal static string JqlLiteral(string value) =>
        $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";

    /// <summary>
    /// The Jira fields the list displays. As with Azure DevOps, named rather than defaulted: a
    /// Jira issue carries every custom field its project defines.
    /// </summary>
    public static readonly string[] JiraFields =
    [
        "summary",
        "status",
        "issuetype",
        "assignee",
        "reporter",
        "updated",
        "created",
        "labels",
        "priority",
    ];
}
