using System.Globalization;
using System.Text.Json;

namespace Workbench.Core;

/// <summary>Making a new issue.</summary>
public sealed partial class JiraClient
{
    private IReadOnlyDictionary<string, string>? newTypes;

    private string CreateMeta => $"issue/createmeta/{Uri.EscapeDataString(Connection.ProjectKey)}/issuetypes";

    public async Task<IReadOnlyList<string>> ListNewTypesAsync(CancellationToken ct = default) =>
        [.. (await ReadNewTypesAsync(ct)).Keys];

    /// <summary>The types this account may create in the project, by name, with the id each has.</summary>
    private async Task<IReadOnlyDictionary<string, string>> ReadNewTypesAsync(CancellationToken ct)
    {
        if (newTypes is not null) return newTypes;
        using var json = await SendAsync(HttpMethod.Get, $"{CreateMeta}?maxResults=200", null, ct);
        return newTypes = json.RootElement.GetProperty("issueTypes").EnumerateArray()
            .DistinctBy(t => Text(t, "name")).ToDictionary(t => Text(t, "name"), t => Text(t, "id"));
    }

    public async Task<WorkItemForm> NewAsync(string type, CancellationToken ct = default)
    {
        var id = (await ReadNewTypesAsync(ct))[type];
        using var json = await SendAsync(HttpMethod.Get, $"{CreateMeta}/{id}?maxResults=200", null, ct);

        // The type and the project are what was chosen to get here.
        var fields = json.RootElement.GetProperty("fields").EnumerateArray()
            .Select(f => (Id: Text(f, "fieldId"), Meta: f))
            .Where(f => f.Id is not ("issuetype" or "project") && !NotFields.Contains(f.Id))
            .Select(f => ReadField(f.Id, f.Meta, f.Meta.TryGetProperty("defaultValue", out var value) ? value : default))
            .OrderBy(f => f.Required ? 0 : 1)
            .ThenBy(f => Array.IndexOf(First, f.Id) is var at and >= 0 ? at : First.Length)
            .ToArray();

        return new WorkItemForm(WorkItemForm.Blank(type), fields, "");
    }

    public async Task<WorkItem> CreateAsync(
        WorkItemForm form, IReadOnlyDictionary<string, string> values, CancellationToken ct = default)
    {
        var fields = new Dictionary<string, object?>
        {
            ["project"] = new { key = Connection.ProjectKey },
            ["issuetype"] = new { id = (await ReadNewTypesAsync(ct))[form.Item.Type] },
        };
        foreach (var field in form.Fields)
            if (values.TryGetValue(field.Id, out var value))
                fields[field.Id] = await ToJiraAsync(form.Item, field, value, ct);

        using var made = await SendAsync(HttpMethod.Post, "issue", new { fields }, ct);
        var item = form.Item with
        {
            Id = int.TryParse(Text(made.RootElement, "id"), CultureInfo.InvariantCulture, out var id) ? id : 0,
            Key = Text(made.RootElement, "key"),
            Title = values.GetValueOrDefault("summary", ""),
            Url = Connection.IssuePage(Text(made.RootElement, "key")),
        };

        try
        {
            using var json = await SendAsync(HttpMethod.Get, IssuePath(item), null, ct);
            return ReadIssue(json.RootElement);
        }
        catch (TrackerException)
        {
            // It exists. Reporting this as a failure would have it made a second time.
            return item;
        }
    }
}
