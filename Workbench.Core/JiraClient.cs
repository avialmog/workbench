using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Workbench.Core;

/// <summary>
/// A Jira Cloud client, for the work items list. All of it reads, except
/// <see cref="SaveAsync"/>.
///
/// As with the Azure DevOps client, the <see cref="HttpClient"/> is taken rather than made, so
/// the tests can hand it recorded payloads and exercise the paging and the field flattening for
/// real without a site or a token.
/// </summary>
public sealed partial class JiraClient(HttpClient http, JiraConnection connection) : IWorkItemSource
{
    /// <summary>
    /// Jira caps a page of search results. Asking for more is not an error - the server simply
    /// returns fewer than requested, which is a quieter way to lose half a list.
    /// </summary>
    public const int PageLimit = 100;

    public string Name => "Jira";

    public JiraConnection Connection { get; } = connection;

    /// <summary>
    /// The resolved API root, once known. Null until the first call for a scoped token, because
    /// finding it costs a round trip that an unscoped token never needs to pay.
    /// </summary>
    private Uri? apiRoot;

    /// <summary>
    /// Where this client's calls go.
    ///
    /// For an unscoped token that is the site's own domain and is known without asking anyone.
    /// For a token with scopes it is Atlassian's gateway, addressed by a cloud id that only the
    /// site can tell us - so the first call resolves it and every later call reuses the answer.
    /// The lookup is not locked: two calls racing here both get the same id from the same place
    /// and the second simply overwrites the first with an equal value, which is cheaper than
    /// serialising every request behind a semaphore for a value that never changes.
    /// </summary>
    private async Task<Uri> RootAsync(CancellationToken ct)
    {
        if (Connection.TokenKind == JiraTokenKind.ApiToken) return Connection.SiteApiRoot;
        if (apiRoot is not null) return apiRoot;

        return apiRoot = JiraConnection.GatewayApiRoot(await ReadCloudIdAsync(ct));
    }

    /// <summary>
    /// Asks the site for its cloud id.
    ///
    /// This is the one call that goes to the site's domain when a scoped token is in use, and it
    /// is also the one call that needs no credential: _edge/tenant_info answers a plain browser.
    /// The client's Authorization header rides along because it is set on the HttpClient rather
    /// than per request, which is harmless - the endpoint ignores it.
    /// </summary>
    internal async Task<string> ReadCloudIdAsync(CancellationToken ct = default)
    {
        using var json = await SendAsync(HttpMethod.Get, Connection.TenantInfoUrl, null, ct);

        var cloudId = Text(json.RootElement, "cloudId");
        if (string.IsNullOrEmpty(cloudId))
            throw new TrackerException(
                $"{Connection.TenantInfoUrl.Host} did not report a cloud id, which is needed to " +
                "use an API token with scopes. Check that the site address is the Jira site " +
                "itself, such as https://example.atlassian.net.");

        return cloudId;
    }

    /// <summary>The custom field this site keeps the sprint in, once looked up.</summary>
    private string? sprintField;

    /// <summary>
    /// Finds the sprint field. Its id differs from site to site ("customfield_10020" on many, and
    /// not on others), but its type is the same everywhere, so the site is asked for its fields
    /// and the type is what is matched.
    /// </summary>
    public async Task PrepareAsync(CancellationToken ct = default)
    {
        if (sprintField is not null) return;
        using var json = await SendAsync(HttpMethod.Get, "field", null, ct);

        sprintField = json.RootElement.EnumerateArray()
            .Where(f => f.TryGetProperty("schema", out var schema) &&
                        Text(schema, "custom") == "com.pyxis.greenhopper.jira:gh-sprint")
            .Select(f => Text(f, "id"))
            .FirstOrDefault(id => id.Length > 0);
    }

    /// <summary>
    /// An issue keeps every sprint it has been through. The one that is running is the one people
    /// mean; failing that, the last in the list is the latest it was put in.
    /// </summary>
    private string Sprint(JsonElement fields)
    {
        if (sprintField is null || fields.ValueKind != JsonValueKind.Object ||
            !fields.TryGetProperty(sprintField, out var value) || value.ValueKind != JsonValueKind.Array)
            return "";

        var sprints = value.EnumerateArray().ToArray();
        var active = sprints.Where(s => Text(s, "state") == "active").ToArray();
        return (active.Length > 0 ? active : sprints).Select(s => Text(s, "name")).LastOrDefault() ?? "";
    }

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
    public Task<IReadOnlyList<WorkItem>> GetWorkItemsAsync(
        WorkItemQuery query, int maxItems = 400, CancellationToken ct = default) =>
        RunQueryAsync(Render(query), maxItems, ct);

    public async Task<IReadOnlyList<WorkItem>> RunQueryAsync(
        string jql, int maxItems = 400, CancellationToken ct = default)
    {
        var items = new List<WorkItem>();
        string? pageToken = null;

        while (items.Count < maxItems)
        {
            var body = new Dictionary<string, object>
            {
                ["jql"] = jql,
                ["fields"] = sprintField is null
                    ? WorkItemQuery.JiraFields
                    : [.. WorkItemQuery.JiraFields, sprintField],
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

    /// <summary>
    /// Everyone who can be given an issue in the project. The server takes its page of accounts
    /// first and drops the ones that do not qualify afterwards, so a short page is not the last
    /// one; only an empty page is. Stopped at ten all the same.
    /// </summary>
    public async Task<IReadOnlyList<Person>> ListPeopleAsync(CancellationToken ct = default)
    {
        const int size = 200;
        var found = new List<Person>();

        for (var page = 0; page < 10; page++)
        {
            using var json = await SendAsync(HttpMethod.Get,
                $"user/assignable/search?project={Uri.EscapeDataString(Connection.ProjectKey)}" +
                $"&startAt={page * size}&maxResults={size}", null, ct);
            if (json.RootElement.GetArrayLength() == 0) break;

            found.AddRange(json.RootElement.EnumerateArray()
                .Select(p => new Person(Text(p, "accountId"), Text(p, "displayName"))));
        }

        return Person.InOrder(found);
    }

    /// <summary>From the same answer as the types, which lists each type's statuses under it.</summary>
    public async Task<IReadOnlyList<string>> ListStatesAsync(CancellationToken ct = default)
    {
        using var json = await SendAsync(
            HttpMethod.Get, $"project/{Uri.EscapeDataString(Connection.ProjectKey)}/statuses", null, ct);

        return [.. json.RootElement.EnumerateArray()
            .Where(t => t.TryGetProperty("statuses", out var statuses) && statuses.ValueKind == JsonValueKind.Array)
            .SelectMany(t => t.GetProperty("statuses").EnumerateArray())
            .Select(s => Text(s, "name"))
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
            Reporter = fields.ValueKind == JsonValueKind.Object &&
                       fields.TryGetProperty("reporter", out var reporter)
                ? Text(reporter, "displayName")
                : "",
            ChangedDate = Date(fields, "updated"),
            CreatedDate = Date(fields, "created"),
            IterationPath = Sprint(fields),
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
        HttpMethod method, string path, object? body, CancellationToken ct) =>
        await SendAsync(method, new Uri(await RootAsync(ct), path), body, ct);

    private async Task<JsonDocument> SendAsync(
        HttpMethod method, Uri url, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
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
                throw new TrackerException(
                    Explain(response, text, Connection.TokenKind, url), response.StatusCode);

            try
            {
                // A successful write answers 204, with no body at all.
                return JsonDocument.Parse(response.StatusCode == HttpStatusCode.NoContent ? "{}" : text);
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
    /// <remarks>
    /// A 404 without either of those did not come from Jira: Atlassian answers for a site name
    /// nobody has with a 404 and a singular <c>errorMessage</c> saying the site is "temporarily
    /// unavailable", which is misleading enough not to quote. So that case blames the address.
    /// The gateway is excepted, because by then the site has already answered with its cloud id.
    /// </remarks>
    internal static string Explain(
        HttpResponseMessage response, string body, JiraTokenKind kind, Uri url)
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
            404 when url.Host != "api.atlassian.com" =>
                $"no Jira site at {url.Host}. Check the site address in settings; it is the first " +
                "part of the address your browser shows when Jira is open",
            404 => "no such project or route at this address",
            429 => "too many requests; Jira is rate limiting this account",
            _ => response.ReasonPhrase ?? "the request failed",
        };

        var message = string.IsNullOrEmpty(detail)
            ? $"{(int)response.StatusCode}: {reason}."
            : $"{(int)response.StatusCode}: {detail}";

        var hint = Hint((int)response.StatusCode, kind);
        return hint is null ? message : $"{message} {hint}";
    }

    /// <summary>
    /// What a status code most often means given which kind of token is in use.
    ///
    /// This exists because Atlassian's two token kinds fail in a way that points at the wrong
    /// thing. A token with scopes is rejected outright on the site's own domain, and the answer
    /// is a 401 - indistinguishable, from the message alone, from a mistyped token. Someone who
    /// created a scoped token and left this program set to the plain kind will therefore be told
    /// their credential is wrong when it is perfectly good and only the address is wrong. The
    /// hint costs nothing and saves that hour.
    /// </summary>
    private static string? Hint(int status, JiraTokenKind kind) => (status, kind) switch
    {
        (401, JiraTokenKind.ApiToken) =>
            "If this token was created with “Create API token with scopes”, change the token kind " +
            "in settings: a scoped token is always refused on the site's own domain, whatever it " +
            "is paired with.",

        (401, JiraTokenKind.ScopedApiToken) =>
            "Check that the e-mail address is the account the token was created for - Jira " +
            "authenticates on the pair, so a good token beside the wrong address is still a 401.",

        (403, JiraTokenKind.ScopedApiToken) =>
            "A 403 on a scoped token usually means a scope was not granted rather than a " +
            "permission missing: this program reads issues, the project's statuses and the " +
            "current user, and a token without the matching read scopes fails on exactly those " +
            "calls. Scopes cannot be added to a token once it is made, so this needs a new one.",

        _ => null,
    };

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
