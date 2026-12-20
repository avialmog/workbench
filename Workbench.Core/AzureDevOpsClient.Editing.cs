using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Workbench.Core;

/// <summary>One work item, with all its fields, to read and to change.</summary>
public sealed partial class AzureDevOpsClient
{
    /// <summary>Every field the project knows and its type. Read once; it does not change while this runs.</summary>
    private Dictionary<string, (string Type, bool ReadOnly, bool IsPerson)>? fieldTypes;

    /// <summary>
    /// Fields the API calls writable and that nobody writes: the numbers behind the two paths, and
    /// the dates and names the process fills in by itself when the state moves.
    /// </summary>
    private static readonly HashSet<string> KeptByTheServer = new(StringComparer.Ordinal)
    {
        "System.IterationId", "System.AreaId", "System.TeamProject", "System.WorkItemType",
        "System.ChangedBy", "System.History", "Microsoft.VSTS.Common.StateChangeDate",
        "Microsoft.VSTS.Common.ActivatedDate", "Microsoft.VSTS.Common.ActivatedBy",
        "Microsoft.VSTS.Common.ResolvedDate", "Microsoft.VSTS.Common.ResolvedBy",
        "Microsoft.VSTS.Common.ClosedDate", "Microsoft.VSTS.Common.ClosedBy",
        "Microsoft.VSTS.Common.StackRank",
    };

    private static readonly string[] First =
        ["System.Title", "System.State", "System.AssignedTo", "Microsoft.VSTS.Common.Priority", "System.Tags"];

    public async Task<WorkItemForm> OpenAsync(WorkItem item, CancellationToken ct = default)
    {
        using var current = await GetAsync(Connection.ProjectRoot, $"wit/workitems/{item.Id}", [], ct);
        var fields = await ReadFieldsAsync(item.Type, current.RootElement.GetProperty("fields"), ct);

        return new WorkItemForm(ReadWorkItem(current.RootElement), fields,
            current.RootElement.TryGetProperty("rev", out var rev) ? rev.ToString() : "");
    }

    private async Task<EditableField[]> ReadFieldsAsync(string type, JsonElement values, CancellationToken ct)
    {
        using var offered = await GetAsync(Connection.ProjectRoot,
            $"wit/workitemtypes/{Uri.EscapeDataString(type)}/fields", [("$expand", "all")], ct);

        if (fieldTypes is null)
        {
            using var all = await GetAsync(Connection.ProjectRoot, "wit/fields", [], ct);
            fieldTypes = all.RootElement.GetProperty("value").EnumerateArray().ToDictionary(
                f => Text(f, "referenceName"),
                f => (Text(f, "type"), IsTrue(f, "readOnly"), IsTrue(f, "isIdentity")), StringComparer.Ordinal);
        }

        return [.. offered.RootElement.GetProperty("value").EnumerateArray()
            .Select(f => ReadField(f, values, fieldTypes)).OfType<EditableField>()
            .OrderBy(f => Array.IndexOf(First, f.Id) is var at and >= 0 ? at : First.Length)];
    }

    private static EditableField? ReadField(JsonElement offered, JsonElement values,
        Dictionary<string, (string Type, bool ReadOnly, bool IsPerson)> types)
    {
        var id = Text(offered, "referenceName");
        if (KeptByTheServer.Contains(id) || !types.TryGetValue(id, out var known) || known.ReadOnly)
            return null;

        var value = !values.TryGetProperty(id, out var raw) ? "" : raw.ValueKind switch
        {
            JsonValueKind.Object => Text(raw, "displayName"),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => raw.ToString(),
        };

        var field = new EditableField(id, Text(offered, "name"), FieldKind.Text, value)
        {
            Type = known.Type,
            Required = IsTrue(offered, "alwaysRequired"),
        };
        if (known.IsPerson) return field with { Kind = FieldKind.Person };

        var allowed = offered.TryGetProperty("allowedValues", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(v => v.ToString()).Where(v => v.Length > 0).ToArray()
            : [];
        // A single value is a suggestion, as with "Found In", which offers only "<None>".
        if (allowed.Length > 1)
            return field with { Kind = FieldKind.Choice, Options = [.. allowed.Select(v => new FieldOption(v, v))] };

        switch (known.Type)
        {
            case "integer" or "double":
                return field with { Kind = FieldKind.Number };
            case "boolean":
                return field with { Kind = FieldKind.Choice, Options = [new("true", "true"), new("false", "false")] };
            case "dateTime":
                return field with
                {
                    Kind = FieldKind.Date,
                    Value = DateOf(values, id)?.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                };
            case "html":
                // Formatting cannot be put back once it has been flattened, so text that has any
                // is shown and not offered for editing.
                return PlainFromHtml(value) is { } plain
                    ? field with { Kind = FieldKind.MultiLine, Value = plain }
                    : field with { Kind = FieldKind.ReadOnly, Value = Flatten(value) };
            case "plainText" when id != "System.Tags":
                return field with { Kind = FieldKind.MultiLine };
            default:
                return field;
        }
    }

    /// <summary>
    /// Sends the revision the form was opened at, so that the server itself refuses the edit if
    /// anyone has changed the item since.
    /// </summary>
    public async Task<WorkItem> SaveAsync(
        WorkItemForm form, IReadOnlyDictionary<string, string> changes, CancellationToken ct = default)
    {
        if (changes.Count == 0) return form.Item;

        var patch = Patch(form, changes);
        var id = form.Item.Id;
        using var json = await SendAsync($"wit/workitems/{id}", version => new HttpRequestMessage(
            HttpMethod.Patch, new Uri(Connection.ProjectRoot, $"wit/workitems/{id}?api-version={version}"))
        {
            Content = JsonContent.Create(patch, new MediaTypeHeaderValue("application/json-patch+json")),
        }, ct);

        return ReadWorkItem(json.RootElement);
    }

    private static List<object> Patch(WorkItemForm form, IReadOnlyDictionary<string, string> changes)
    {
        var patch = new List<object>();
        if (int.TryParse(form.Version, CultureInfo.InvariantCulture, out var revision))
            patch.Add(new { op = "test", path = "/rev", value = revision });

        foreach (var field in form.Fields)
        {
            if (!changes.TryGetValue(field.Id, out var value)) continue;
            var path = $"/fields/{field.Id}";

            patch.Add(field.Type switch
            {
                "integer" or "double" or "boolean" or "dateTime" when value.Length == 0 => new { op = "remove", path },
                "integer" or "double" => new { op = "add", path, value = double.Parse(value, CultureInfo.InvariantCulture) },
                "boolean" => new { op = "add", path, value = value == "true" },
                "dateTime" => new
                {
                    op = "add", path,
                    value = new DateTimeOffset(DateTime.Parse(value, CultureInfo.InvariantCulture))
                        .ToString("O", CultureInfo.InvariantCulture),
                },
                "html" => new { op = "add", path, value = HtmlFromPlain(value) },
                _ => new { op = "add", path, value },
            });
        }

        return patch;
    }

    /// <summary>The text of HTML that is nothing but lines, or null when it has anything more.</summary>
    internal static string? PlainFromHtml(string html)
    {
        var text = Regex.Replace(html, @"<br\s*/?>\s*</(div|p)>|<br\s*/?>|</(div|p)>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<(div|p|span)>|</span>", "", RegexOptions.IgnoreCase);
        return Regex.IsMatch(text, "<[a-zA-Z/!]")
            ? null
            : WebUtility.HtmlDecode(text).Replace('\u00a0', ' ').Trim();
    }

    internal static string HtmlFromPlain(string text) => text.Length == 0
        ? ""
        : string.Concat(text.ReplaceLineEndings("\n").Split('\n')
            .Select(line => $"<div>{(line.Length == 0 ? "<br>" : WebUtility.HtmlEncode(line))}</div>"));

    private static string Flatten(string html) =>
        WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", " ")).Trim();

    private static bool IsTrue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
