using System.Collections.Concurrent;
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
/// A client for the handful of endpoints this application needs. All of it reads, except
/// <see cref="SaveAsync"/> and <see cref="StartAsync"/>.
///
/// The <see cref="HttpClient"/> is taken rather than made so that the tests can hand it a handler
/// that answers from recorded payloads. Everything below the transport - the request shapes, the
/// chunking, the field flattening - is then exercised for real without a server or a token.
/// </summary>
public sealed partial class AzureDevOpsClient(HttpClient http, Connection connection) : IWorkItemSource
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
        // Redirects are deliberately not followed. An unauthenticated request to the API is
        // answered with a redirect to the sign-in host, and following it turns a clean "you are
        // not signed in" into 203 and a page of HTML from a host nobody asked for - the error
        // then names spsprod*.vssps.visualstudio.com, which is not where the request went and
        // not a name that means anything to the person reading it. Left unfollowed, the status
        // and the Location say what happened.
        //
        // The cost is that a legacy {org}.visualstudio.com address, which redirects to
        // dev.azure.com, no longer silently works. That is a fair trade: it was never the
        // configured address doing the work, and the error now says so.
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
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

    /// <summary>Read once: both lists ask for it, and it takes a request for every team.</summary>
    private IReadOnlyList<Person>? people;

    /// <summary>
    /// Everyone in the project's teams. The API has no list of who may be assigned work, and this
    /// is the nearest to it that does not need access to the whole directory.
    /// </summary>
    public async Task<IReadOnlyList<Person>> ListPeopleAsync(CancellationToken ct = default)
    {
        if (people is not null) return people;

        var teams = $"projects/{Uri.EscapeDataString(Connection.Project)}/teams";
        using var list = await GetAsync(Connection.OrganizationRoot, teams, [("$top", "100")], ct);

        var found = new List<Person>();
        foreach (var team in list.RootElement.GetProperty("value").EnumerateArray())
        {
            using var members = await GetAsync(Connection.OrganizationRoot,
                $"{teams}/{Text(team, "id")}/members", [("$top", "500")], ct);
            found.AddRange(members.RootElement.GetProperty("value").EnumerateArray()
                .Select(m => m.GetProperty("identity"))
                // A group inside a team is listed as a member of it.
                .Where(who => !IsTrue(who, "isContainer"))
                .Select(who => new Person(Text(who, "uniqueName"), Text(who, "displayName"))));
        }

        return people = Person.InOrder(found);
    }

    // ---- work items -------------------------------------------------------------------------

    /// <summary>
    /// Runs the query, then fetches the fields for the ids it returned. Two round trips are not
    /// an oversight: WIQL answers with ids only, by design, because the same query can match tens
    /// of thousands of items and the server will not render all of them.
    /// </summary>
    public Task<IReadOnlyList<WorkItem>> GetWorkItemsAsync(
        WorkItemQuery query, int maxItems = 400, CancellationToken ct = default) =>
        RunQueryAsync(query.ToWiql(), maxItems, ct);

    public async Task<IReadOnlyList<WorkItem>> RunQueryAsync(
        string query, int maxItems = 400, CancellationToken ct = default)
    {
        var ids = await QueryIdsAsync(query, ct);
        if (ids.Count == 0) return [];

        // WIQL has already put them in order - newest first, when the filters wrote it - so
        // cutting the tail keeps the ones asked for first.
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

    public Task<IReadOnlyList<int>> QueryIdsAsync(WorkItemQuery query, CancellationToken ct = default) =>
        QueryIdsAsync(query.ToWiql(), ct);

    private async Task<IReadOnlyList<int>> QueryIdsAsync(string wiql, CancellationToken ct)
    {
        using var json = await PostAsync(Connection.ProjectRoot, "wit/wiql",
            new { query = wiql }, ct);

        // A query over links succeeds and answers in a different property. Reading that as no
        // matches would be a lie, and one nobody could see through.
        if (json.RootElement.TryGetProperty("workItemRelations", out _))
            throw new TrackerException(
                "This query returns links between work items, which this list cannot show. " +
                "Use a flat query: SELECT [System.Id] FROM WorkItems WHERE …");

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

    public async Task<IReadOnlyList<string>> ListStatesAsync(CancellationToken ct = default)
    {
        using var json = await GetAsync(Connection.ProjectRoot, "wit/workitemtypes", [], ct);
        return [.. json.RootElement.GetProperty("value").EnumerateArray()
            .Where(t => t.TryGetProperty("states", out var states) && states.ValueKind == JsonValueKind.Array)
            .SelectMany(t => t.GetProperty("states").EnumerateArray())
            .Select(s => Text(s, "name"))
            .Where(name => !string.IsNullOrEmpty(name))
            .Distinct(StringComparer.Ordinal)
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
            Reporter = Identity(fields, "System.CreatedBy"),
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
        int top = 50, IReadOnlyList<int>? definitionIds = null, string? requestedFor = null,
        CancellationToken ct = default)
    {
        var parameters = new List<(string, string)>
        {
            ("$top", top.ToString(CultureInfo.InvariantCulture)),
            ("queryOrder", "queueTimeDescending"),
        };

        if (definitionIds is { Count: > 0 })
            parameters.Add(("definitions", string.Join(",", definitionIds)));

        if (requestedFor is not null) parameters.Add(("requestedFor", requestedFor));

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
            DefinitionId = definition.ValueKind == JsonValueKind.Object &&
                           definition.TryGetProperty("id", out var pipeline)
                ? pipeline.GetInt32()
                : 0,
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
            RequestedForId = element.TryGetProperty("requestedFor", out who) ? Text(who, "id") : "",
            Reason = Text(element, "reason"),
        };
    }

    // ---- git: pull requests -----------------------------------------------------------------

    /// <summary>
    /// The identity id of whoever the token belongs to, remembered after the first call.
    ///
    /// Needed because the pull request search criteria identify a person by id and not by name.
    /// connectionData is the same call <see cref="WhoAmIAsync"/> makes - it returns the display
    /// name and the id together - so this is one request per run of the program, not one per
    /// refresh.
    ///
    /// Returns an empty string if the server answers without an id rather than throwing. The
    /// caller then declines to send a scope that needs one, which is the honest outcome: a
    /// request with the criterion silently dropped would answer a different question.
    /// </summary>
    public async Task<string> MyIdentityIdAsync(CancellationToken ct = default)
    {
        if (identityId is { } remembered) return remembered;

        using var json = await GetAsync(Connection.OrganizationRoot, "connectionData", [], ct);
        identityId = json.RootElement.TryGetProperty("authenticatedUser", out var identity)
            ? Text(identity, "id")
            : "";

        return identityId;
    }

    private string? identityId;

    /// <summary>
    /// The project's pull requests, newest first.
    ///
    /// This is the project-wide resource rather than the per-repository one, so a project with
    /// forty repositories is one request and not forty. The repository filter is a search
    /// criterion on the same call.
    /// </summary>
    public async Task<IReadOnlyList<PullRequest>> GetPullRequestsAsync(
        PullRequestQuery query, int top = 50, CancellationToken ct = default)
    {
        using var json = await GetAsync(
            Connection.ProjectRoot, "git/pullrequests", query.ToParameters(top), ct);

        return [.. Values(json.RootElement).Select(ReadPullRequest)];
    }

    /// <summary>
    /// The project's repositories, for the filter list. Disabled ones are dropped: a disabled
    /// repository takes no pull requests, so offering it as a filter offers a choice whose only
    /// answer is an empty list.
    /// </summary>
    public async Task<IReadOnlyList<GitRepository>> ListRepositoriesAsync(
        CancellationToken ct = default)
    {
        using var json = await GetAsync(Connection.ProjectRoot, "git/repositories", [], ct);

        return [.. Values(json.RootElement)
            .Select(repo => new GitRepository(
                Text(repo, "id"), Text(repo, "name"), Bool(repo, "isDisabled")))
            .Where(repo => !repo.IsDisabled && repo.Name.Length > 0)
            .OrderBy(repo => repo.Name, StringComparer.CurrentCulture)];
    }

    internal static PullRequest ReadPullRequest(JsonElement element)
    {
        var status = Text(element, "status");

        var repositoryName = "";
        var repositoryId = "";
        if (element.TryGetProperty("repository", out var repository) &&
            repository.ValueKind == JsonValueKind.Object)
        {
            repositoryName = Text(repository, "name");
            repositoryId = Text(repository, "id");
        }

        var author = "";
        var authorId = "";
        if (element.TryGetProperty("createdBy", out var createdBy) &&
            createdBy.ValueKind == JsonValueKind.Object)
        {
            author = Text(createdBy, "displayName");
            authorId = Text(createdBy, "id");
        }

        var reviewers = new List<PullRequestReviewer>();
        if (element.TryGetProperty("reviewers", out var listed) &&
            listed.ValueKind == JsonValueKind.Array)
        {
            foreach (var reviewer in listed.EnumerateArray())
                reviewers.Add(new PullRequestReviewer
                {
                    Id = Text(reviewer, "id"),
                    DisplayName = Text(reviewer, "displayName"),
                    Vote = Int(reviewer, "vote"),
                    IsRequired = Bool(reviewer, "isRequired"),
                    HasDeclined = Bool(reviewer, "hasDeclined"),
                });
        }

        return new PullRequest
        {
            Id = Int(element, "pullRequestId"),
            Title = Text(element, "title"),
            RepositoryName = repositoryName,
            RepositoryId = repositoryId,
            State = PullRequest.ReadState(status),
            RawStatus = status,
            CreatedBy = author,
            CreatedById = authorId,
            CreatedAt = DateOf(element, "creationDate"),
            ClosedAt = DateOf(element, "closedDate"),
            SourceRef = Text(element, "sourceRefName"),
            TargetRef = Text(element, "targetRefName"),
            IsDraft = Bool(element, "isDraft"),
            MergeStatus = Text(element, "mergeStatus"),
            Reviewers = reviewers,
        };
    }

    // ---- transport --------------------------------------------------------------------------

    private Task<JsonDocument> GetAsync(
        Uri root, string path, IReadOnlyList<(string Key, string Value)> parameters,
        CancellationToken ct) =>
        SendAsync(path, version =>
        {
            var query = new StringBuilder($"?api-version={version}");
            foreach (var (key, value) in parameters)
                query.Append('&').Append(Uri.EscapeDataString(key)).Append('=')
                     .Append(Uri.EscapeDataString(value));

            return new HttpRequestMessage(HttpMethod.Get, new Uri(root, path + query));
        }, ct);

    private Task<JsonDocument> PostAsync(Uri root, string path, object body, CancellationToken ct) =>
        SendAsync(path, version => new HttpRequestMessage(
            HttpMethod.Post, new Uri(root, $"{path}?api-version={version}"))
        {
            Content = JsonContent.Create(body),
        }, ct);

    /// <summary>
    /// The resources this server has told us it will only serve as a preview, so that the
    /// suffix is asked for once and then sent straight away. Per resource, not per client: the
    /// preview flag belongs to the resource, and sending it to one that has reached general
    /// availability can be refused in its turn.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> previewOnly = new(StringComparer.Ordinal);

    /// <summary>
    /// Sends the request at the released API version, and if the server answers that this
    /// particular resource exists only as a preview, sends it again with the preview suffix and
    /// remembers the resource so the next call goes straight there.
    ///
    /// The retry is narrow on purpose: one 400, recognised by the server's own wording, one
    /// repeat. Anything broader would re-send requests that failed for a reason repeating cannot
    /// mend, and a write is not something to resend on a guess. This refusal is safe to repeat
    /// even for an edit, because the server gives it before looking at what was asked.
    ///
    /// The request arrives as a delegate rather than ready-made because an
    /// <see cref="HttpRequestMessage"/> cannot be sent twice - its content has been read by
    /// then - so the retry has to build a fresh one.
    /// </summary>
    private async Task<JsonDocument> SendAsync(
        string path, Func<string, HttpRequestMessage> build, CancellationToken ct)
    {
        if (previewOnly.ContainsKey(path))
            return await SendAtAsync(build, Connection.PreviewApiVersion, path, ct);

        try
        {
            return await SendAtAsync(build, Connection.ApiVersion, path, ct);
        }
        catch (TrackerException error) when (NeedsPreview(error))
        {
            previewOnly.TryAdd(path, 0);
            return await SendAtAsync(build, Connection.PreviewApiVersion, path, ct);
        }
    }

    private async Task<JsonDocument> SendAtAsync(
        Func<string, HttpRequestMessage> build, string version, string path, CancellationToken ct)
    {
        using var request = build(version);
        return await SendOnceAsync(request, path, ct);
    }

    /// <summary>
    /// Recognises the one refusal worth retrying. Azure DevOps says it in these words: "The
    /// requested version 7.1 of the resource is under preview. The -preview flag must be
    /// supplied in the api-version for such requests." Both halves are checked, so a 400 that
    /// merely mentions a preview elsewhere in its text does not trigger a second request.
    /// </summary>
    private static bool NeedsPreview(TrackerException error) =>
        error.Status == HttpStatusCode.BadRequest &&
        error.Message.Contains("under preview", StringComparison.OrdinalIgnoreCase) &&
        error.Message.Contains("-preview", StringComparison.OrdinalIgnoreCase);

    private async Task<JsonDocument> SendOnceAsync(
        HttpRequestMessage request, string path, CancellationToken ct)
    {
        var text = await SendForTextAsync(request, path, "json", ct);
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException error)
        {
            throw new TrackerException(
                $"Could not read the answer from {request.RequestUri?.Host}: {error.Message}");
        }
    }

    private async Task<string> SendForTextAsync(
        HttpRequestMessage request, string path, string expected, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException error)
        {
            throw new TrackerException(
                $"Could not reach {request.RequestUri?.Host}: {error.Message} (asking for {path})");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TrackerException(
                $"{request.RequestUri?.Host} did not answer in time. (asking for {path})");
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                throw new TrackerException(Explain(response, text, path), response.StatusCode);

            // A rejected token does not always come back as a 401. Azure DevOps answers an
            // unauthenticated browser-shaped request with 200 or 203 and the HTML of its sign-in
            // page, and a client that only checks the status code then fails while parsing, with
            // a message about an unexpected character rather than about the token. Checking the
            // content type turns that into the error it actually is.
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!mediaType.Contains(expected, StringComparison.OrdinalIgnoreCase))
                throw new TrackerException(
                    $"{request.RequestUri?.Host} answered {(int)response.StatusCode} with " +
                    $"{(string.IsNullOrEmpty(mediaType) ? "no content type" : mediaType)} instead " +
                    $"of {expected}, which is what it does when the personal access token is wrong, " +
                    $"expired, or lacks the scope for this call. (asking for {path})",
                    response.StatusCode);

            return text;
        }
    }

    /// <summary>
    /// Turns an error response into one sentence. Azure DevOps puts its message in a `message`
    /// property; when that is missing the status line is all there is.
    ///
    /// The resource is named at the end because the API's own message often does not say which
    /// call it is about - "the requested version of the resource is under preview" is the same
    /// sentence whichever resource refused - and without it a report of the error cannot be
    /// traced back to the request that caused it.
    /// </summary>
    private static string Explain(HttpResponseMessage response, string body, string path)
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
            301 or 302 or 303 or 307 or 308 => Redirect(response),
            401 or 203 => "the personal access token was not accepted",
            403 => "the token is valid but lacks the scope for this call",
            404 => "no such organization, project or route at this address",
            _ => response.ReasonPhrase ?? "the request failed",
        };

        var sentence = string.IsNullOrEmpty(detail)
            ? $"{(int)response.StatusCode}: {reason}."
            : $"{(int)response.StatusCode}: {detail}";

        return $"{sentence} (asking for {path})";
    }

    /// <summary>
    /// Says what a redirect means, which depends entirely on where it points. Azure DevOps sends
    /// an unauthenticated API request to its sign-in page, so a redirect there is an
    /// authentication failure wearing a 302; a redirect anywhere else means the configured
    /// address is not the one actually serving the API, which is a different thing to fix.
    /// </summary>
    private static string Redirect(HttpResponseMessage response)
    {
        var target = response.Headers.Location;
        var where = target is null ? "" : target.IsAbsoluteUri ? target.Host : target.OriginalString;

        if (target is not null && target.OriginalString.Contains("_signin", StringComparison.OrdinalIgnoreCase))
            return "the personal access token was not accepted - the server answered with its " +
                   "sign-in page, which is what it does when the token is wrong, expired, " +
                   "revoked, or made for a different organization";

        return string.IsNullOrEmpty(where)
            ? "the server redirected the request instead of answering it"
            : $"the server redirected the request to {where} instead of answering it, so the " +
              "configured address is not the one serving the API";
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

    /// <summary>
    /// The list out of a response, whichever shape it arrived in.
    ///
    /// Every Azure DevOps list this client reads is wrapped as <c>{"value": [...], "count": n}</c>
    /// - but the pull request documentation declares its 200 as a bare array while its own sample
    /// shows the envelope, and the page does not explain the difference. This one resource is
    /// therefore read both ways rather than betting on which half of the page is right; an empty
    /// list is returned for anything else, because a missing list is not an error worth throwing
    /// over when the alternative is a blank panel with a message.
    /// </summary>
    private static IEnumerable<JsonElement> Values(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root.EnumerateArray();

        if (root.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray();

        return [];
    }

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number)
            ? number
            : 0;

    /// <summary>
    /// A flag, where absent means false. Azure DevOps leaves isDraft and isRequired out of the
    /// payload rather than sending false, so "not there" and "not true" have to be the same
    /// answer - otherwise every pull request from a server that omits the field reads as a draft
    /// of unknown status.
    /// </summary>
    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
