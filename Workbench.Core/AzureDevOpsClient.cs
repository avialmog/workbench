using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Workbench.Core;

/// <summary>
/// Raised for anything the server said no to, carrying the status code and the API's own message
/// rather than a generic failure. The interface shows this text verbatim: Azure DevOps' errors
/// are specific ("TF401019: The Git repository does not exist", "VS402337: ..."), and a replaced
/// message would cost the one piece of information worth having.
/// </summary>
public sealed class TrackerException(string message, HttpStatusCode? status = null)
    : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>
/// A read-only client for the handful of endpoints this application needs.
///
/// The <see cref="HttpClient"/> is taken rather than made so that the tests can hand it a handler
/// that answers from recorded payloads. Everything below the transport - the request shapes, the
/// chunking, the field flattening - is then exercised for real without a server or a token.
/// </summary>
public sealed class AzureDevOpsClient(HttpClient http, Connection connection) : IWorkItemSource
{
    public string Name => "Azure DevOps";

    public string Render(WorkItemQuery query) => query.ToWiql();

    /// <summary>
    /// The documented ceiling on <c>workitemsbatch</c>. Asking for 201 ids is an error, not a
    /// truncated answer, so the id list is cut into chunks of this size.
    /// </summary>
    public const int BatchLimit = 200;

    public Connection Connection { get; } = connection;

    /// <summary>
    /// Builds the client the application uses. A personal access token goes in a Basic header
    /// with an empty user name, which is Azure DevOps' documented scheme.
    /// </summary>
    public static HttpClient CreateHttpClient(string personalAccessToken)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var basic = Convert.ToBase64String(Encoding.ASCII.GetBytes(":" + personalAccessToken));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", basic);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    // ---- connection -------------------------------------------------------------------------

    /// <summary>
    /// Proves the token and the organization before anything else is tried. connectionData is the
    /// cheapest authenticated call there is and it comes back with the identity the token belongs
    /// to, which is the thing a person actually wants to see confirmed.
    /// </summary>
    public async Task<string> WhoAmIAsync(CancellationToken ct = default)
    {
        using var json = await GetAsync(Connection.OrganizationRoot, "connectionData", [], ct);
        var identity = json.RootElement.GetProperty("authenticatedUser");
        var name = Text(identity, "providerDisplayName");
        return string.IsNullOrEmpty(name) ? Text(identity, "id") : name;
    }

    public async Task<IReadOnlyList<ProjectSummary>> ListProjectsAsync(CancellationToken ct = default)
    {
        using var json = await GetAsync(Connection.OrganizationRoot, "projects",
            [("$top", "500"), ("stateFilter", "wellFormed")], ct);

        return [.. json.RootElement.GetProperty("value").EnumerateArray().Select(p =>
            new ProjectSummary(Text(p, "id"), Text(p, "name"), Text(p, "description")))];
    }

    // ---- work items -------------------------------------------------------------------------

    /// <summary>
    /// Runs the query, then fetches the fields for the ids it returned. Two round trips are not
    /// an oversight: WIQL answers with ids only, by design, because the same query can match tens
    /// of thousands of items and the server will not render all of them.
    /// </summary>
    public async Task<IReadOnlyList<WorkItem>> GetWorkItemsAsync(
        WorkItemQuery query, int maxItems = 400, CancellationToken ct = default)
    {
        var ids = await QueryIdsAsync(query, ct);
        if (ids.Count == 0) return [];

        // WIQL has already ordered by changed date, so cutting the tail keeps the newest.
        var wanted = ids.Take(maxItems).ToArray();
        var items = new List<WorkItem>(wanted.Length);

        foreach (var chunk in Chunks(wanted, BatchLimit))
        {
            using var json = await PostAsync(Connection.ProjectRoot, "wit/workitemsbatch",
                new { ids = chunk, fields = WorkItemQuery.AzureFields }, ct);

            items.AddRange(json.RootElement.GetProperty("value").EnumerateArray().Select(ReadWorkItem));
        }

        // The batch endpoint answers in whatever order it likes, so the query's order is
        // reapplied here against the ids it gave rather than trusted to survive the round trip.
        var rank = wanted.Select((id, index) => (id, index))
            .ToDictionary(pair => pair.id, pair => pair.index);
        return [.. items.OrderBy(item => rank.TryGetValue(item.Id, out var r) ? r : int.MaxValue)];
    }

    public async Task<IReadOnlyList<int>> QueryIdsAsync(
        WorkItemQuery query, CancellationToken ct = default)
    {
        using var json = await PostAsync(Connection.ProjectRoot, "wit/wiql",
            new { query = query.ToWiql() }, ct);

        if (!json.RootElement.TryGetProperty("workItems", out var list)) return [];
        return [.. list.EnumerateArray().Select(w => w.GetProperty("id").GetInt32())];
    }

    /// <summary>The project's work item types, for the type filter.</summary>
    public async Task<IReadOnlyList<string>> ListTypesAsync(CancellationToken ct = default)
    {
        using var json = await GetAsync(Connection.ProjectRoot, "wit/workitemtypes", [], ct);
        return [.. json.RootElement.GetProperty("value").EnumerateArray()
            .Select(t => Text(t, "name"))
            .Where(name => !string.IsNullOrEmpty(name))
            .Order(StringComparer.CurrentCulture)];
    }

    private WorkItem ReadWorkItem(JsonElement element)
    {
        var fields = element.GetProperty("fields");
        var id = element.GetProperty("id").GetInt32();
        var state = Field(fields, "System.State");

        return new WorkItem
        {
            Id = id,
            // Azure DevOps has no key separate from the id; the number is what people quote.
            Key = id.ToString(CultureInfo.InvariantCulture),
            Type = Field(fields, "System.WorkItemType"),
            Title = Field(fields, "System.Title"),
            State = state,
            AssignedTo = Identity(fields, "System.AssignedTo"),
            ChangedDate = Date(fields, "System.ChangedDate"),
            CreatedDate = Date(fields, "System.CreatedDate"),
            IterationPath = Field(fields, "System.IterationPath"),
            Tags = Field(fields, "System.Tags"),
            Priority = Number(fields, "Microsoft.VSTS.Common.Priority"),
            Url = Connection.WorkItemPage(id),
            // By name, because the process template is what decides which states are terminal
            // and the API does not say. Jira, which does say, is read the other way.
            IsOpen = !WorkItemQuery.TerminalStates.Contains(state, StringComparer.OrdinalIgnoreCase),
        };
    }

    // ---- pipelines --------------------------------------------------------------------------

    /// <summary>
    /// The most recent runs, newest first. This uses the Build API rather than the newer
    /// Pipelines API because only the Build API will filter and order server-side; the Pipelines
    /// API's run list takes no query order at all, so the newest runs would have to be found by
    /// fetching every run of every pipeline and sorting here.
    /// </summary>
    public async Task<IReadOnlyList<PipelineRun>> GetRunsAsync(
        int top = 50, IReadOnlyList<int>? definitionIds = null, CancellationToken ct = default)
    {
        var parameters = new List<(string, string)>
        {
            ("$top", top.ToString(CultureInfo.InvariantCulture)),
            ("queryOrder", "queueTimeDescending"),
        };

        if (definitionIds is { Count: > 0 })
            parameters.Add(("definitions", string.Join(",", definitionIds)));

        using var json = await GetAsync(Connection.ProjectRoot, "build/builds", parameters, ct);
        return [.. json.RootElement.GetProperty("value").EnumerateArray().Select(ReadRun)];
    }

    public async Task<IReadOnlyList<PipelineDefinition>> ListDefinitionsAsync(
        CancellationToken ct = default)
    {
        using var json = await GetAsync(Connection.ProjectRoot, "build/definitions",
            [("$top", "1000"), ("queryOrder", "definitionNameAscending")], ct);

        return [.. json.RootElement.GetProperty("value").EnumerateArray().Select(d =>
            new PipelineDefinition(
                d.GetProperty("id").GetInt32(), Text(d, "name"), Text(d, "path")))];
    }

    internal static PipelineRun ReadRun(JsonElement element)
    {
        var status = Text(element, "status");
        var result = Text(element, "result");

        return new PipelineRun
        {
            Id = element.GetProperty("id").GetInt32(),
            Number = Text(element, "buildNumber"),
            PipelineName = element.TryGetProperty("definition", out var definition)
                ? Text(definition, "name")
                : "",
            Outcome = PipelineRun.ReadOutcome(status, result),
            RawStatus = status,
            RawResult = result,
            QueuedAt = DateOf(element, "queueTime"),
            StartedAt = DateOf(element, "startTime"),
            FinishedAt = DateOf(element, "finishTime"),
            Branch = Text(element, "sourceBranch"),
            RequestedFor = element.TryGetProperty("requestedFor", out var who)
                ? Text(who, "displayName")
                : "",
            Reason = Text(element, "reason"),
        };
    }

    // ---- transport --------------------------------------------------------------------------

    private async Task<JsonDocument> GetAsync(
        Uri root, string path, IReadOnlyList<(string Key, string Value)> parameters,
        CancellationToken ct)
    {
        var query = new StringBuilder($"?api-version={Connection.ApiVersion}");
        foreach (var (key, value) in parameters)
            query.Append('&').Append(Uri.EscapeDataString(key)).Append('=')
                 .Append(Uri.EscapeDataString(value));

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(root, path + query));
        return await SendAsync(request, ct);
    }

    private async Task<JsonDocument> PostAsync(Uri root, string path, object body, CancellationToken ct)
    {
        var url = new Uri(root, $"{path}?api-version={Connection.ApiVersion}");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body),
        };
        return await SendAsync(request, ct);
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException error)
        {
            throw new TrackerException(
                $"Could not reach {request.RequestUri?.Host}: {error.Message}");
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

            // A rejected token does not always come back as a 401. Azure DevOps answers an
            // unauthenticated browser-shaped request with 200 or 203 and the HTML of its sign-in
            // page, and a client that only checks the status code then fails while parsing, with
            // a message about an unexpected character rather than about the token. Checking the
            // content type turns that into the error it actually is.
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
                throw new TrackerException(
                    $"{request.RequestUri?.Host} answered {(int)response.StatusCode} with " +
                    $"{(string.IsNullOrEmpty(mediaType) ? "no content type" : mediaType)} instead " +
                    "of JSON, which is what it does when the personal access token is wrong, " +
                    "expired, or lacks the scope for this call.",
                    response.StatusCode);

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
    /// Turns an error response into one sentence. Azure DevOps puts its message in a `message`
    /// property; when that is missing the status line is all there is.
    /// </summary>
    private static string Explain(HttpResponseMessage response, string body)
    {
        var detail = "";
        try
        {
            using var json = JsonDocument.Parse(body);
            detail = Text(json.RootElement, "message");
        }
        catch (JsonException)
        {
            // An HTML error page, which carries nothing worth quoting.
        }

        var reason = (int)response.StatusCode switch
        {
            401 or 203 => "the personal access token was not accepted",
            403 => "the token is valid but lacks the scope for this call",
            404 => "no such organization, project or route at this address",
            _ => response.ReasonPhrase ?? "the request failed",
        };

        return string.IsNullOrEmpty(detail)
            ? $"{(int)response.StatusCode}: {reason}."
            : $"{(int)response.StatusCode}: {detail}";
    }

    // ---- reading JSON -------------------------------------------------------------------------

    private static IEnumerable<T[]> Chunks<T>(T[] source, int size)
    {
        for (var start = 0; start < source.Length; start += size)
            yield return source[start..Math.Min(start + size, source.Length)];
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static string Field(JsonElement fields, string name) => Text(fields, name);

    /// <summary>
    /// An identity field is an object with a display name, except on an older server or when the
    /// value was never set, where it is a bare string or absent. Both are read rather than one
    /// assumed, because the difference shows up as every row having a blank assignee.
    /// </summary>
    private static string Identity(JsonElement fields, string name)
    {
        if (!fields.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Object => Text(value, "displayName"),
            _ => "",
        };
    }

    private static DateTimeOffset? Date(JsonElement fields, string name) => DateOf(fields, name);

    private static DateTimeOffset? DateOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String &&
        DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;

    /// <summary>
    /// Azure DevOps grades priority 1 to 4 as a number, while Jira names it. The column shows
    /// whichever the tracker said, so the number becomes its own text here rather than the model
    /// carrying two shapes of the same column.
    /// </summary>
    private static string Number(JsonElement fields, string name) =>
        fields.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32().ToString(CultureInfo.InvariantCulture)
            : "";
}
