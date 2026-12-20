using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Workbench.Core;

/// <summary>Making a new work item.</summary>
public sealed partial class AzureDevOpsClient
{
    /// <summary>
    /// Without the types the process itself calls hidden - code review requests, test suites and
    /// the like - which are made by other parts of Azure DevOps and are no use made by hand.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListNewTypesAsync(CancellationToken ct = default)
    {
        var types = await ListTypesAsync(ct);
        try
        {
            using var json = await GetAsync(Connection.ProjectRoot,
                "wit/workitemtypecategories/Microsoft.HiddenCategory", [], ct);
            var hidden = json.RootElement.GetProperty("workItemTypes").EnumerateArray()
                .Select(t => Text(t, "name")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. types.Where(t => !hidden.Contains(t))];
        }
        catch (TrackerException)
        {
            // A list with a few too many in it is better than none.
            return types;
        }
    }

    public async Task<WorkItemForm> NewAsync(string type, CancellationToken ct = default)
    {
        // Reads what a new item of this type would start with. Nothing is made by asking.
        using var template = await GetAsync(Connection.ProjectRoot, NewPath(type), [], ct);
        var fields = await ReadFieldsAsync(type, template.RootElement.GetProperty("fields"), ct);

        // A new item starts in the state its process says it does; any other is refused.
        return new WorkItemForm(WorkItemForm.Blank(type),
            [.. fields.Where(f => f.Id is not ("System.State" or "System.Reason"))], "");
    }

    public async Task<WorkItem> CreateAsync(
        WorkItemForm form, IReadOnlyDictionary<string, string> values, CancellationToken ct = default)
    {
        var path = NewPath(form.Item.Type);
        using var request = new HttpRequestMessage(HttpMethod.Post,
            new Uri(Connection.ProjectRoot, $"{path}?api-version={Connection.ApiVersion}"))
        {
            Content = JsonContent.Create(Patch(form, values), new MediaTypeHeaderValue("application/json-patch+json")),
        };
        using var json = await SendOnceAsync(request, path, ct);
        return ReadWorkItem(json.RootElement);
    }

    /// <summary>The dollar sign is part of the address, and is what tells a type from an id.</summary>
    private static string NewPath(string type) => $"wit/workitems/${Uri.EscapeDataString(type)}";
}
