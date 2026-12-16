using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Workbench.Core;

/// <summary>
/// A read-only Jira Cloud client, for the work items list.
///
/// As with the Azure DevOps client, the <see cref="HttpClient"/> is taken rather than made, so
/// the tests can hand it recorded payloads and exercise the paging and the field flattening for
/// real without a site or a token.
/// </summary>
public sealed class JiraClient(HttpClient http, JiraConnection connection) : IWorkItemSource
{
    /// <summary>
    /// Jira caps a page of search results. Asking for more is not an error - the server simply
    /// returns fewer than requested, which is a quieter way to lose half a list.
    /// </summary>
    public const int PageLimit = 100;

    public string Name => "Jira";

    public JiraConnection Connection { get; } = connection;

    public string Render(WorkItemQuery query) => query.ToJql(Connection.ProjectKey);

    /// <summary>
    /// Jira Cloud authenticates on the account's e-mail and an API token, sent as basic
    /// authentication. The token is created at id.atlassian.net, not inside Jira.
    /// </summary>
    public static HttpClient CreateHttpClient(string email, string apiToken)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var pair = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email}:{apiToken}"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", pair);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    public async Task<string> WhoAmIAsync(CancellationToken ct = default)
    {
        using var json = await SendAsync(HttpMethod.Get, "myself", null, ct);
        var name = Text(json.RootElement, "displayName");
        return string.IsNullOrEmpty(name) ? Text(json.RootElement, "accountId") : name;
    }

    /// <summary>
    /// Runs the JQL and reads the issues straight out of the answer.
    ///
    /// One round trip per page, and no second call to fetch fields: unlike WIQL, which returns
    /// ids and nothing else, Jira's search returns the issues with whatever fields were asked
    /// for.
    /// </summary>
    public async Task<IReadOnlyList<WorkItem>> GetWorkItemsAsync(
        WorkItemQuery query, int maxItems = 400, CancellationToken ct = default)
    {
        var jql = Render(query);
        var items = new List<WorkItem>();
        string? pageToken = null;

        while (items.Count < maxItems)
        {
            var body = new Dictionary<string, object>
            {
                ["jql"] = jql,
                ["fields"] = WorkItemQuery.JiraFields,
                ["maxResults"] = Math.Min(PageLimit, maxItems - items.Count),
            };
            if (pageToken is not null) body["nextPageToken"] = pageToken;

            using var json = await SendAsync(HttpMethod.Post, "search/jql", body, ct);

            if (json.RootElement.TryGetProperty("issues", out var issues))
                items.AddRange(issues.EnumerateArray().Select(ReadIssue));

            // Paging is by an opaque token, not by an offset: the older startAt parameter was
            // removed along with the /search endpoint this one replaced. The last page is the one
            // that carries no token, which is also how a page of zero issues ends the loop.
            pageToken = json.RootElement.TryGetProperty("nextPageToken", out var token) &&
                        token.ValueKind == JsonValueKind.String
                ? token.GetString()
                : null;

            if (pageToken is null) break;
        }

        return items.Count > maxItems ? items[..maxItems] : items;
    }

    /// <summary>
    /// The issue types the project actually uses. Taken from the project's statuses rather than
    /// from the site-wide type list, which on a site with several projects offers types this
    /// project has never seen.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListTypesAsync(CancellationToken ct = default)
    {
        using var json = await SendAsync(
            HttpMethod.Get, $"project/{Uri.EscapeDataString(Connection.ProjectKey)}/statuses", null, ct);

        return [.. json.RootElement.EnumerateArray()
            .Select(t => Text(t, "name"))
            .Where(name => !string.IsNullOrEmpty(name))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.CurrentCulture)];
    }

    internal WorkItem ReadIssue(JsonElement issue)
    {
        var fields = issue.TryGetProperty("fields", out var f) ? f : default;
        var key = Text(issue, "key");

        return new WorkItem
        {
            // Jira's id is a string of digits in the JSON, not a number.
            Id = int.TryParse(Text(issue, "id"), CultureInfo.InvariantCulture, out var id) ? id : 0,
            Key = key,
            Type = Named(fields, "issuetype"),
            Title = Text(fields, "summary"),
            State = Named(fields, "status"),
            AssignedTo = fields.ValueKind == JsonValueKind.Object &&
                         fields.TryGetProperty("assignee", out var assignee)
                ? Text(assignee, "displayName")
                : "",
            ChangedDate = Date(fields, "updated"),
            CreatedDate = Date(fields, "created"),
            Tags = Labels(fields),
            Priority = Named(fields, "priority"),
            Url = string.IsNullOrEmpty(key) ? null : Connection.IssuePage(key),
            IsOpen = !IsDone(fields),
        };
    }

    /// <summary>
    /// Whether the issue is finished, from its status category rather than its status name.
    ///
    /// Every Jira project can rename every status it has, so "Done" as a name proves nothing,
    /// while the category key is one of three fixed values the API guarantees. A project with a
    /// status called "Shipped" in the Done category is read correctly here and would not be by
    /// any list of names.
    /// </summary>
    private static bool IsDone(JsonElement fields)
    {
        if (fields.ValueKind != JsonValueKind.Object) return false;
        if (!fields.TryGetProperty("status", out var status)) return false;
        if (!status.TryGetProperty("statusCategory", out var category)) return false;

        return string.Equals(Text(category, "key"), "done", StringComparison.OrdinalIgnoreCase);
    }

    private static string Labels(JsonElement fields) =>
        fields.ValueKind == JsonValueKind.Object &&
        fields.TryGetProperty("labels", out var labels) &&
        labels.ValueKind == JsonValueKind.Array
            ? string.Join("; ", labels.EnumerateArray()
                .Where(l => l.ValueKind == JsonValueKind.String)
                .Select(l => l.GetString()))
            : "";

    /// <summary>
    /// Most of what the list shows is a nested object with a name: the issue type, the status,
    /// the priority. An unset priority is null rather than absent, which is why the value kind is
    /// checked and not only the presence of the property.
    /// </summary>
    private static string Named(JsonElement fields, string property) =>
        fields.ValueKind == JsonValueKind.Object &&
        fields.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Object
            ? Text(value, "name")
            : "";

    // ---- transport --------------------------------------------------------------------------

    private async Task<JsonDocument> SendAsync(
        HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(Connection.ApiRoot, path));
        if (body is not null) request.Content = JsonContent.Create(body);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException error)
        {
            throw new TrackerException($"Could not reach {request.RequestUri?.Host}: {error.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TrackerException($"{request.RequestUri?.Host} did not answer in time.");
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                throw new TrackerException(Explain(response, text), response.StatusCode);

            try
            {
                return JsonDocument.Parse(text);
            }
            catch (JsonException error)
            {
                throw new TrackerException(
                    $"Could not read the answer from {request.RequestUri?.Host}: {error.Message}",
                    response.StatusCode);
            }
        }
    }

    /// <summary>
    /// Jira reports errors in an <c>errorMessages</c> array, and field-level complaints in an
    /// <c>errors</c> object. A bad JQL arrives in the first and is worth quoting exactly - it
    /// names the clause it could not parse.
    /// </summary>
    private static string Explain(HttpResponseMessage response, string body)
    {
        var detail = "";
        try
        {
            using var json = JsonDocument.Parse(body);

            if (json.RootElement.TryGetProperty("errorMessages", out var messages) &&
                messages.ValueKind == JsonValueKind.Array)
            {
                detail = string.Join(" ", messages.EnumerateArray()
                    .Where(m => m.ValueKind == JsonValueKind.String)
                    .Select(m => m.GetString()));
            }

            if (string.IsNullOrEmpty(detail) &&
                json.RootElement.TryGetProperty("errors", out var errors) &&
                errors.ValueKind == JsonValueKind.Object)
            {
                detail = string.Join(" ", errors.EnumerateObject()
                    .Select(e => $"{e.Name}: {e.Value}"));
            }
        }
        catch (JsonException)
        {
            // An HTML error page, which carries nothing worth quoting.
        }

        var reason = (int)response.StatusCode switch
        {
            401 => "the e-mail address and API token were not accepted",
            403 => "the account is valid but not allowed to do this",
            404 => "no such site, project or route at this address",
            429 => "too many requests; Jira is rate limiting this account",
            _ => response.ReasonPhrase ?? "the request failed",
        };

        return string.IsNullOrEmpty(detail)
            ? $"{(int)response.StatusCode}: {reason}."
            : $"{(int)response.StatusCode}: {detail}";
    }

    private static string Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static DateTimeOffset? Date(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String &&
        DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;
}
