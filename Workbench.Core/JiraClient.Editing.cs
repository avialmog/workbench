using System.Globalization;
using System.Text.Json;

namespace Workbench.Core;

/// <summary>One issue, with all its fields, to read and to change.</summary>
public sealed partial class JiraClient
{
    /// <summary>The status is not a field to Jira, so it is given an id no field can have.</summary>
    internal const string StatusField = "workbench:status";

    /// <summary>Things with a page of their own in Jira, rather than a value to put in a box.</summary>
    private static readonly HashSet<string> NotFields =
        new(StringComparer.Ordinal) { "comment", "attachment", "issuelinks", "worklog", "timetracking" };

    private static readonly string[] First = ["summary", StatusField, "assignee", "priority", "issuetype"];

    /// <summary>
    /// The fields this issue's screen offers this account, with what may be put in each. Jira is
    /// asked rather than assumed, because every project chooses its own.
    /// </summary>
    public async Task<WorkItemForm> OpenAsync(WorkItem item, CancellationToken ct = default)
    {
        using var issue = await SendAsync(HttpMethod.Get, IssuePath(item), null, ct);
        using var meta = await SendAsync(HttpMethod.Get, $"{IssuePath(item)}/editmeta", null, ct);
        using var moves = await SendAsync(HttpMethod.Get, $"{IssuePath(item)}/transitions", null, ct);

        var current = ReadIssue(issue.RootElement);
        var values = issue.RootElement.GetProperty("fields");

        // Jira moves an issue by a transition rather than by naming a status, and lists only the
        // ones open to this account from here. Two can lead to the same status.
        var transitions = moves.RootElement.GetProperty("transitions").EnumerateArray()
            .Select(t => (Id: Text(t, "id"), Name: Text(t, "name"), To: Named(t, "to"))).ToArray();
        var status = new EditableField(StatusField, "Status", FieldKind.Choice)
        {
            Required = true,
            Options =
            [
                new FieldOption("", current.State),
                .. transitions.Where(t => t.To != current.State).Select(t => new FieldOption(t.Id,
                    transitions.Count(other => other.To == t.To) > 1 ? $"{t.To} ({t.Name})" : t.To)),
            ],
        };

        var fields = meta.RootElement.GetProperty("fields").EnumerateObject()
            .Where(f => !NotFields.Contains(f.Name))
            .Select(f => ReadField(f.Name, f.Value, values.TryGetProperty(f.Name, out var value) ? value : default))
            .Append(status)
            .OrderBy(f => Array.IndexOf(First, f.Id) is var at and >= 0 ? at : First.Length)
            .ToArray();

        return new WorkItemForm(current, fields, Text(values, "updated"));
    }

    private static EditableField ReadField(string id, JsonElement meta, JsonElement value)
    {
        var schema = meta.GetProperty("schema");
        var (type, items, custom) = (Text(schema, "type"), Text(schema, "items"), Text(schema, "custom"));
        var field = new EditableField(id, Text(meta, "name"), FieldKind.ReadOnly, Display(value))
        {
            Required = meta.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.True,
        };

        if (id is "description" or "environment" || custom.EndsWith(":textarea", StringComparison.Ordinal))
        {
            var (text, kept) = RichText.Read(value);
            return field with { Kind = FieldKind.MultiLine, Type = "richtext", Value = text, Kept = kept };
        }

        FieldOption[]? options = null;
        if (meta.TryGetProperty("allowedValues", out var allowed) && allowed.ValueKind == JsonValueKind.Array)
            options = [.. allowed.EnumerateArray().Where(o => Text(o, "id").Length > 0)
                .SelectMany(o => type == "option-with-child" ? WithChildren(o) : [Option(o)])];

        switch (type)
        {
            case "string" when options is null:
                return field with { Kind = FieldKind.Text, Type = "text" };
            case "number":
                return field with { Kind = FieldKind.Number, Type = "number" };
            case "date":
                return field with { Kind = FieldKind.Date, Type = "text" };
            case "user":
                return field with { Kind = FieldKind.Person, Type = "user" };
            case "issuelink" when id == "parent":
                return field with { Kind = FieldKind.Text, Type = "issue", Value = Text(value, "key") };

            case "option-with-child" when options is not null:
                return field with
                {
                    Kind = FieldKind.Choice, Type = "cascade", Options = options,
                    Value = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("child", out var child)
                        ? $"{Text(value, "id")}/{Text(child, "id")}"
                        : Text(value, "id"),
                };

            case "option" or "priority" or "issuetype" or "version" or "component" when options is not null:
                return field with
                {
                    Kind = FieldKind.Choice, Type = "option", Options = options, Value = Text(value, "id"),
                };

            case "array" when items is "option" or "version" or "component" && options is { Length: > 0 }:
                return field with
                {
                    Kind = FieldKind.MultiChoice, Type = "options", Options = options,
                    Value = string.Join("\n", Items(value).Select(v => Text(v, "id"))),
                };

            case "array" when items == "string" &&
                              (id == "labels" || custom.EndsWith(":labels", StringComparison.Ordinal)):
                return field with
                {
                    Kind = FieldKind.Tags, Type = "labels",
                    Value = string.Join(" ", Items(value).Select(v => v.GetString())),
                };

            default:
                return field;
        }
    }

    private static FieldOption Option(JsonElement option) => new(Text(option, "id"), Display(option));

    private static IEnumerable<FieldOption> WithChildren(JsonElement option)
    {
        yield return Option(option);
        if (!option.TryGetProperty("children", out var children)) yield break;
        foreach (var child in Items(children))
            yield return new($"{Text(option, "id")}/{Text(child, "id")}", $"{Display(option)} › {Display(child)}");
    }

    private static IEnumerable<JsonElement> Items(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    /// <summary>Something readable out of any value, for the fields that are only shown.</summary>
    private static string Display(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String or JsonValueKind.Number => value.ToString(),
        JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Select(Display).Where(v => v.Length > 0)),
        JsonValueKind.Object => new[] { "displayName", "value", "name", "key" }
            .Select(name => Text(value, name)).FirstOrDefault(v => v.Length > 0) ?? "",
        _ => "",
    };

    /// <summary>
    /// Jira takes the status and the fields in two separate requests, so one can succeed and the
    /// other fail. Everything that can be checked is checked before either is sent, the status
    /// goes first because a workflow is the likeliest to refuse, and if the second does fail the
    /// message says that the first went through.
    ///
    /// Jira has no way to refuse an edit made from an old copy, so the time it was last changed is
    /// compared just before writing. That leaves a moment in which someone could still get in
    /// between, against the hours a form can be left open without it.
    /// </summary>
    public async Task<WorkItem> SaveAsync(
        WorkItemForm form, IReadOnlyDictionary<string, string> changes, CancellationToken ct = default)
    {
        var item = form.Item;
        if (changes.Count == 0) return item;

        var fields = new Dictionary<string, object?>();
        foreach (var field in form.Fields)
            if (field.Id != StatusField && changes.TryGetValue(field.Id, out var value))
                fields[field.Id] = await ToJiraAsync(item, field, value, ct);

        using (var now = await SendAsync(HttpMethod.Get, $"{IssuePath(item)}?fields=updated", null, ct))
            if (Text(now.RootElement.GetProperty("fields"), "updated") != form.Version)
                throw new TrackerException(
                    $"{item.Key} has been changed in Jira since it was opened here, so nothing was saved. " +
                    "Read it again to see it as it is now.");

        var moved = changes.TryGetValue(StatusField, out var transition) && transition.Length > 0;
        if (moved)
            (await SendAsync(HttpMethod.Post, $"{IssuePath(item)}/transitions",
                new { transition = new { id = transition } }, ct)).Dispose();

        if (fields.Count > 0)
        {
            try
            {
                (await SendAsync(HttpMethod.Put, IssuePath(item), new { fields }, ct)).Dispose();
            }
            catch (TrackerException error) when (moved)
            {
                throw new TrackerException(
                    $"The status of {item.Key} was changed, but the rest was not saved. {error.Message}", error.Status);
            }
        }

        // Read directly rather than searched for: Jira's search lags behind its writes by a few
        // seconds and would show the old values.
        try
        {
            using var json = await SendAsync(HttpMethod.Get, IssuePath(item), null, ct);
            return ReadIssue(json.RootElement);
        }
        catch (TrackerException)
        {
            // It is saved; failing to read it back must not be reported as failing to save.
            return item with { Title = changes.GetValueOrDefault("summary", item.Title) };
        }
    }

    private async Task<object?> ToJiraAsync(
        WorkItem item, EditableField field, string value, CancellationToken ct)
    {
        switch (field.Type)
        {
            case "richtext":
                return RichText.Write(value, field.Kept);
            case "options":
                return value.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(id => new { id }).ToArray();
            case "labels":
                return value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        }

        if (value.Length == 0) return null;

        return field.Type switch
        {
            "number" => double.Parse(value, CultureInfo.InvariantCulture),
            "user" => new { accountId = await FindPersonAsync(item, field, value, ct) },
            "issue" => new { key = value },
            "option" => new { id = value },
            "cascade" => value.Split('/') is [var parent, var child]
                ? new { id = parent, child = new { id = child } }
                : new { id = value },
            _ => value,
        };
    }

    /// <summary>
    /// Jira names people by account id, so a typed name has to lead to exactly one of them.
    /// Guessing between two would hand someone's work to the wrong one.
    /// </summary>
    private async Task<string> FindPersonAsync(
        WorkItem item, EditableField field, string name, CancellationToken ct)
    {
        // The assignee has to be someone who may be given this issue, which is its own question.
        var search = field.Id == "assignee"
            ? $"user/assignable/search?{(item.Key.Length > 0 ? "issueKey" : "project")}=" +
              $"{Uri.EscapeDataString(item.Key.Length > 0 ? item.Key : Connection.ProjectKey)}&query="
            : "user/search?query=";
        using var json = await SendAsync(
            HttpMethod.Get, $"{search}{Uri.EscapeDataString(name)}&maxResults=50", null, ct);

        var people = json.RootElement.EnumerateArray()
            .Select(p => (Id: Text(p, "accountId"), Name: Text(p, "displayName"))).ToArray();
        var exact = people.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();

        return (exact.Length > 0 ? exact : people) switch
        {
            [var one] => one.Id,
            [] => throw new TrackerException($"{field.Name}: nobody who can be chosen matches “{name}”."),
            var several => throw new TrackerException(
                $"{field.Name}: “{name}” matches more than one person: " +
                $"{string.Join(", ", several.Take(8).Select(p => p.Name))}. Type the full name or the e-mail address."),
        };
    }

    private static string IssuePath(WorkItem item) => $"issue/{Uri.EscapeDataString(item.Key)}";
}
