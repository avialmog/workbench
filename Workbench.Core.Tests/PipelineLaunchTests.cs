using System.Net;
using System.Text.Json;

namespace Workbench.Core.Tests;

/// <summary>Starting a pipeline, and looking inside a run.</summary>
public class PipelineLaunchTests
{
    private const string Classic =
        """
        {"id":12,"name":"release","process":{"type":1},"repository":{"type":"TfsGit","id":"r1","defaultBranch":"refs/heads/main"},
         "variables":{"Config":{"value":"Release","allowOverride":true},"Fixed":{"value":"x"},
                      "Key":{"isSecret":true,"allowOverride":true}}}
        """;

    private const string Yaml =
        """
        {"id":13,"name":"web","process":{"type":2,"yamlFilename":"/ci.yml"},
         "repository":{"type":"TfsGit","id":"r1","defaultBranch":"refs/heads/main"}}
        """;

    private const string File =
        """
        parameters:
        - name: environment
          displayName: Where to
          type: string
          default: test
          values: [test, production]
        - name: clean
          type: boolean
          default: false
        - name: count
          type: number
          default: 3
        steps:
        - script: echo
        """;

    private const string Started =
        """{"id":900,"buildNumber":"20261217.1","status":"notStarted","definition":{"id":12,"name":"release"}}""";

    [Fact]
    public async Task AClassicPipelineOffersTheVariablesThatCanBeSetWhenQueueing()
    {
        var launch = await new StubTransport().Json(Classic).Client().ReadLaunchAsync(12);

        Assert.Equal(("main", false), (launch.Branch, launch.IsYaml));
        Assert.Equal(["Config", "Key"], launch.Parameters.Select(p => p.Name));
        Assert.Equal([FieldKind.Text, FieldKind.Secret], launch.Parameters.Select(p => p.Kind));
    }

    [Fact]
    public async Task AYamlPipelineOffersTheParametersInItsFileOnThatBranch()
    {
        var stub = new StubTransport().Json(Yaml).Respond(HttpStatusCode.OK, File, "text/plain");

        var launch = await stub.Client().ReadLaunchAsync(13, "feature/x");

        Assert.Contains("commitOrBranch=refs%2Fheads%2Ffeature%2Fx", stub.Requests[1].RequestUri!.AbsoluteUri);
        Assert.Null(launch.Problem);
        Assert.Equal(["Where to", "clean", "count"], launch.Parameters.Select(p => p.Name));
        Assert.Equal([FieldKind.Choice, FieldKind.Choice, FieldKind.Number], launch.Parameters.Select(p => p.Kind));
        Assert.Equal(["test", "production"], launch.Parameters[0].Options.Select(o => o.Id));
    }

    [Fact]
    public async Task AFileThatCannotBeReadStillLeavesAPipelineThatCanBeRun()
    {
        var launch = await new StubTransport().Json(Yaml).Respond(HttpStatusCode.NotFound, "{}").Client().ReadLaunchAsync(13);
        Assert.NotNull(launch.Problem);
        Assert.Empty(launch.Parameters);
    }

    [Fact]
    public async Task OnlyTheChangedVariablesAreSentAndAsTheStringTheApiWants()
    {
        var stub = new StubTransport().Json(Classic).Json(Started);
        var client = stub.Client();

        var run = await client.StartAsync(
            await client.ReadLaunchAsync(12), "main", new Dictionary<string, string> { ["Config"] = "Debug" });

        Assert.Equal(900, run.Id);
        Assert.Equal(HttpMethod.Post, stub.Requests[1].Method);
        using var body = JsonDocument.Parse(stub.Bodies[1]);
        Assert.Equal(12, body.RootElement.GetProperty("definition").GetProperty("id").GetInt32());
        Assert.Equal("refs/heads/main", body.RootElement.GetProperty("sourceBranch").GetString());
        Assert.Equal("""{"Config":"Debug"}""", body.RootElement.GetProperty("parameters").GetString());
        Assert.False(body.RootElement.TryGetProperty("templateParameters", out _));
    }

    [Fact]
    public async Task YamlParametersAreSentAsAnObject()
    {
        var stub = new StubTransport().Json(Yaml).Respond(HttpStatusCode.OK, File, "text/plain").Json(Started);
        var client = stub.Client();

        await client.StartAsync(await client.ReadLaunchAsync(13), "main",
            new Dictionary<string, string> { ["environment"] = "production" });

        using var body = JsonDocument.Parse(stub.Bodies[2]);
        Assert.Equal("""{"environment":"production"}""", body.RootElement.GetProperty("templateParameters").GetRawText());
        Assert.False(body.RootElement.TryGetProperty("parameters", out _));
    }

    [Fact]
    public async Task ARefusedStartIsNotTriedAgain()
    {
        // Even with the wording that makes a read be repeated: twice could be two runs.
        var stub = new StubTransport().Json(Classic).Respond(HttpStatusCode.BadRequest,
            """{"message":"The requested version is under preview. The -preview flag must be supplied."}""");
        var client = stub.Client();
        var launch = await client.ReadLaunchAsync(12);

        await Assert.ThrowsAsync<TrackerException>(
            () => client.StartAsync(launch, "main", new Dictionary<string, string>()));

        Assert.Equal(2, stub.Requests.Count);
    }

    [Fact]
    public async Task ARunsTimelineIsPutBackInOrderWithItsErrors()
    {
        var stub = new StubTransport()
            .Json("""{"id":5,"buildNumber":"5","status":"completed","result":"failed","sourceVersion":"abc","parameters":"{\"Config\":\"Debug\"}"}""")
            .Json("""
                {"records":[
                 {"id":"t2","parentId":"j","type":"Task","name":"Test","order":2,"state":"completed","result":"failed","issues":[{"message":"1 failed"}]},
                 {"id":"t1","parentId":"j","type":"Task","name":"Build","order":1,"state":"completed","result":"succeeded"},
                 {"id":"j","parentId":"p","type":"Job","name":"Job 1","order":1,"state":"completed","result":"failed"},
                 {"id":"p","parentId":"s","type":"Phase","name":"Phase","order":1},
                 {"id":"s","parentId":null,"type":"Stage","name":"__default","order":1}]}
                """);

        var detail = await stub.Client().ReadRunDetailAsync(5);

        Assert.Equal(["Config = Debug"], detail.Values);
        Assert.Equal([("Job 1", 0), ("Build", 1), ("Test", 1)], detail.Steps.Select(s => (s.Name, s.Depth)));
        Assert.Equal(["1 failed"], detail.Steps[2].Issues);
    }
}
