using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Workbench.Core;

/// <summary>Starting a pipeline, and looking inside a run.</summary>
public sealed partial class AzureDevOpsClient
{
    /// <summary>
    /// What a pipeline can be started with. The YAML file is read from <paramref name="branch"/>,
    /// because that is the copy that will run and its parameters can differ from another branch's.
    /// </summary>
    public async Task<PipelineLaunch> ReadLaunchAsync(
        int definitionId, string? branch = null, CancellationToken ct = default)
    {
        using var json = await GetAsync(Connection.ProjectRoot, $"build/definitions/{definitionId}", [], ct);
        var definition = json.RootElement;
        var repository = definition.TryGetProperty("repository", out var found) ? found : default;

        var from = !string.IsNullOrWhiteSpace(branch) ? FullBranch(branch)
            : repository.ValueKind == JsonValueKind.Object ? Text(repository, "defaultBranch")
            : "";

        var file = definition.TryGetProperty("process", out var process) ? Text(process, "yamlFilename") : "";
        var parameters = new List<EditableField>();
        string? problem = null;

        if (file.Length > 0)
        {
            try
            {
                parameters.AddRange(PipelineYaml.ReadParameters(await ReadFileAsync(repository, from, file, ct)));
            }
            catch (TrackerException error)
            {
                // It can still be run on its defaults, and saying so beats refusing.
                problem = error.Message;
            }
        }

        if (definition.TryGetProperty("variables", out var variables) && variables.ValueKind == JsonValueKind.Object)
            parameters.AddRange(variables.EnumerateObject()
                .Where(v => IsTrue(v.Value, "allowOverride"))
                .Select(v => new EditableField(v.Name, v.Name,
                    IsTrue(v.Value, "isSecret") ? FieldKind.Secret : FieldKind.Text, Text(v.Value, "value"))
                {
                    Type = PipelineYaml.Variable,
                }));

        return new PipelineLaunch(
            definitionId, Text(definition, "name"), ShortBranch(from), file.Length > 0, parameters, problem);
    }

    /// <summary>
    /// Through the Build API rather than the repository's own, because it answers to the same
    /// Build permission as everything else here; reading the file directly would need Code too.
    /// </summary>
    private async Task<string> ReadFileAsync(
        JsonElement repository, string branch, string file, CancellationToken ct)
    {
        var type = Text(repository, "type");
        var query = new StringBuilder()
            .Append("&repository=").Append(Uri.EscapeDataString(Text(repository, type == "TfsGit" ? "id" : "name")))
            .Append("&commitOrBranch=").Append(Uri.EscapeDataString(branch))
            .Append("&path=").Append(Uri.EscapeDataString(file));

        if (repository.TryGetProperty("properties", out var properties) &&
            Text(properties, "connectedServiceId") is { Length: > 0 } service)
            query.Append("&serviceEndpointId=").Append(Uri.EscapeDataString(service));

        var path = $"sourceProviders/{Uri.EscapeDataString(type)}/filecontents";
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Connection.ProjectRoot,
            $"{path}?api-version={Connection.PreviewApiVersion}.1{query}"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));

        return await SendForTextAsync(request, path, "text/plain", ct);
    }

    /// <summary>
    /// Starts a run. Only what was changed is sent, so everything else is decided by the pipeline
    /// as it would be for anyone. Sent once and never retried: twice is two runs.
    /// </summary>
    public async Task<PipelineRun> StartAsync(
        PipelineLaunch launch, string branch, IReadOnlyDictionary<string, string> changes,
        CancellationToken ct = default)
    {
        Dictionary<string, string> Changed(string type) => launch.Parameters
            .Where(p => p.Type == type && changes.ContainsKey(p.Id))
            .ToDictionary(p => p.Id, p => changes[p.Id]);

        var body = new Dictionary<string, object> { ["definition"] = new { id = launch.DefinitionId } };
        if (!string.IsNullOrWhiteSpace(branch)) body["sourceBranch"] = FullBranch(branch);

        // The API takes the variables as JSON inside a string, and the parameters as an object.
        if (Changed(PipelineYaml.Variable) is { Count: > 0 } variables)
            body["parameters"] = JsonSerializer.Serialize(variables);
        if (Changed(PipelineYaml.TemplateParameter) is { Count: > 0 } parameters)
            body["templateParameters"] = parameters;

        using var request = new HttpRequestMessage(HttpMethod.Post,
            new Uri(Connection.ProjectRoot, $"build/builds?api-version={Connection.ApiVersion}"))
        {
            Content = JsonContent.Create(body),
        };
        using var json = await SendOnceAsync(request, "build/builds", ct);
        return ReadRun(json.RootElement);
    }

    /// <summary>"main" as the API wants it. A full ref is left alone, and so is a TFVC path.</summary>
    internal static string FullBranch(string branch)
    {
        branch = branch.Trim();
        return branch.StartsWith("refs/", StringComparison.Ordinal) || branch.StartsWith('$')
            ? branch
            : $"refs/heads/{branch}";
    }

    private static string ShortBranch(string branch) =>
        branch.StartsWith("refs/heads/", StringComparison.Ordinal) ? branch["refs/heads/".Length..] : branch;

    // ---- what a run did ---------------------------------------------------------------------

    public async Task<PipelineRunDetail> ReadRunDetailAsync(int runId, CancellationToken ct = default)
    {
        using var json = await GetAsync(Connection.ProjectRoot, $"build/builds/{runId}", [], ct);
        var build = json.RootElement;

        var message = build.TryGetProperty("triggerInfo", out var trigger) ? Text(trigger, "ci.message") : "";
        var queue = build.TryGetProperty("queue", out var pool) ? Text(pool, "name") : "";

        return new PipelineRunDetail(ReadRun(build), Text(build, "sourceVersion"), message, queue,
            ReadValues(build), await ReadStepsAsync(runId, ct));
    }

    private static IReadOnlyList<string> ReadValues(JsonElement build)
    {
        var values = new List<string>();
        if (build.TryGetProperty("templateParameters", out var parameters) &&
            parameters.ValueKind == JsonValueKind.Object)
            values.AddRange(parameters.EnumerateObject().Select(p => $"{p.Name} = {p.Value}"));

        try
        {
            if (Text(build, "parameters") is { Length: > 0 } text)
            {
                using var variables = JsonDocument.Parse(text);
                values.AddRange(variables.RootElement.EnumerateObject().Select(p => $"{p.Name} = {p.Value}"));
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // Not in the shape it is documented in. The rest of the run is still worth showing.
        }

        return values;
    }

    /// <summary>
    /// The timeline comes as a flat list in which each record names its parent, and is put back
    /// into the order it happened in. Levels that only exist inside Azure DevOps - phases, and the
    /// one stage of a pipeline that has no stages - are stepped over rather than shown.
    /// </summary>
    private async Task<IReadOnlyList<RunStep>> ReadStepsAsync(int runId, CancellationToken ct)
    {
        JsonDocument json;
        try
        {
            json = await GetAsync(Connection.ProjectRoot, $"build/builds/{runId}/timeline", [], ct);
        }
        catch (TrackerException)
        {
            // A run that has not begun has no timeline, and answers with no content or a 404.
            return [];
        }

        using (json)
        {
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("records", out var records)) return [];

            var byParent = records.EnumerateArray().ToLookup(r => Text(r, "parentId"));
            var steps = new List<RunStep>();

            void Add(string parent, int depth)
            {
                foreach (var record in byParent[parent].OrderBy(r =>
                             r.TryGetProperty("order", out var order) && order.TryGetInt32(out var n) ? n : int.MaxValue))
                {
                    var name = Text(record, "name");
                    var shown = Text(record, "type") is "Stage" or "Job" or "Task" && name != "__default";
                    if (shown) steps.Add(ReadStep(record, name, depth));
                    if (Text(record, "id") is { Length: > 0 } id) Add(id, shown ? depth + 1 : depth);
                }
            }

            Add("", 0);
            return steps;
        }
    }

    private static RunStep ReadStep(JsonElement record, string name, int depth) => new(
        name, depth,
        (Text(record, "state"), Text(record, "result")) switch
        {
            ("pending", _) => RunOutcome.Waiting,
            ("inProgress", _) => RunOutcome.Running,
            (_, "succeeded") => RunOutcome.Succeeded,
            (_, "succeededWithIssues") => RunOutcome.PartiallySucceeded,
            (_, "failed") => RunOutcome.Failed,
            (_, "canceled" or "skipped" or "abandoned") => RunOutcome.Canceled,
            _ => RunOutcome.Unknown,
        },
        DateOf(record, "startTime"), DateOf(record, "finishTime"),
        record.TryGetProperty("issues", out var issues) && issues.ValueKind == JsonValueKind.Array
            ? [.. issues.EnumerateArray().Select(i => Text(i, "message").Trim()).Where(m => m.Length > 0).Take(10)]
            : []);
}
