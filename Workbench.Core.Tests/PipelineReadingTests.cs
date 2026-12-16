using System.Text.Json;

namespace Workbench.Core.Tests;

public class PipelineReadingTests
{
    private static JsonElement Run(string json) => JsonDocument.Parse(json).RootElement;

    private const string FullRun = """
    {
      "id": 1884,
      "buildNumber": "20261216.3",
      "status": "completed",
      "result": "partiallySucceeded",
      "queueTime": "2026-12-16T06:02:11.3Z",
      "startTime": "2026-12-16T06:02:44.9Z",
      "finishTime": "2026-12-16T06:14:08.2Z",
      "sourceBranch": "refs/heads/main",
      "reason": "individualCI",
      "definition": { "id": 12, "name": "nightly-integration", "path": "\\CI" },
      "requestedFor": { "displayName": "Dana Rivers", "uniqueName": "dana@fabrikam.example" }
    }
    """;

    [Fact]
    public void ARunIsFlattenedIntoWhatTheListShows()
    {
        var run = AzureDevOpsClient.ReadRun(Run(FullRun));

        Assert.Equal(1884, run.Id);
        Assert.Equal("20261216.3", run.Number);
        Assert.Equal("nightly-integration", run.PipelineName);
        Assert.Equal(RunOutcome.PartiallySucceeded, run.Outcome);
        Assert.Equal("main", run.ShortBranch);
        Assert.Equal("Dana Rivers", run.RequestedFor);
        Assert.True(run.IsFinished);
        // 06:02:44.9 to 06:14:08.2 is eleven minutes and 23.3 seconds.
        Assert.Equal(683.3, run.Duration(DateTimeOffset.UtcNow)!.Value.TotalSeconds, 3);
    }

    [Fact]
    public void TheRunNumberIsNotTheRunId()
    {
        // The number is what Azure DevOps shows on the run and what people quote to each other;
        // the id is what the API and the results URL take. Showing one and linking the other is
        // the mistake this keeps honest.
        var run = AzureDevOpsClient.ReadRun(Run(FullRun));

        Assert.Equal("20261216.3", run.Number);
        Assert.Equal(1884, run.Id);
        Assert.Equal("https://dev.azure.com/contoso/Fabrikam/_build/results?buildId=1884",
            new Connection("contoso", "Fabrikam").BuildPage(run.Id).ToString());
    }

    [Theory]
    // A result, once there is one, settles the outcome whatever the status says.
    [InlineData("completed", "succeeded", RunOutcome.Succeeded)]
    [InlineData("completed", "partiallySucceeded", RunOutcome.PartiallySucceeded)]
    [InlineData("completed", "failed", RunOutcome.Failed)]
    [InlineData("completed", "canceled", RunOutcome.Canceled)]
    // The API has spelt cancellation both ways across versions.
    [InlineData("completed", "cancelled", RunOutcome.Canceled)]
    // No result yet, so the status is the whole story.
    [InlineData("inProgress", null, RunOutcome.Running)]
    [InlineData("notStarted", null, RunOutcome.Waiting)]
    [InlineData("postponed", null, RunOutcome.Waiting)]
    [InlineData("cancelling", null, RunOutcome.Canceled)]
    // Neither, which is what a run reads as while it is being recorded.
    [InlineData("completed", null, RunOutcome.Unknown)]
    [InlineData(null, null, RunOutcome.Unknown)]
    [InlineData("somethingNew", "somethingNew", RunOutcome.Unknown)]
    public void TheTwoFieldsAreReducedToOneOutcome(string? status, string? result, RunOutcome expected)
    {
        Assert.Equal(expected, PipelineRun.ReadOutcome(status, result));
    }

    [Fact]
    public void AnUnknownOutcomeKeepsTheWordsTheServerUsed()
    {
        // The enum cannot grow a case for a status that did not exist when this was written, so
        // the raw pair is carried along and the row can still be read.
        var run = AzureDevOpsClient.ReadRun(Run(
            """{"id":5,"buildNumber":"1","status":"awaitingSomething","result":"mysterious"}"""));

        Assert.Equal(RunOutcome.Unknown, run.Outcome);
        Assert.Equal("awaitingSomething", run.RawStatus);
        Assert.Equal("mysterious", run.RawResult);
    }

    [Theory]
    [InlineData("refs/heads/main", "main")]
    [InlineData("refs/heads/feature/export-fix", "feature/export-fix")]
    [InlineData("refs/tags/v2.4.0", "tag v2.4.0")]
    [InlineData("refs/pull/318/merge", "PR 318")]
    [InlineData("", "")]
    public void TheRefIsShortenedToWhatPeopleCallIt(string branch, string expected)
    {
        var run = AzureDevOpsClient.ReadRun(Run(
            $$"""{"id":1,"buildNumber":"1","sourceBranch":"{{branch}}"}"""));

        Assert.Equal(expected, run.ShortBranch);
    }

    [Fact]
    public void ARunningRunIsMeasuredAgainstNowSoItsDurationTicks()
    {
        var run = AzureDevOpsClient.ReadRun(Run("""
            {"id":9,"buildNumber":"2","status":"inProgress",
             "queueTime":"2026-12-16T10:00:00Z","startTime":"2026-12-16T10:00:30Z"}
            """));

        Assert.False(run.IsFinished);
        Assert.Equal(TimeSpan.FromMinutes(4.5),
            run.Duration(new DateTimeOffset(2026, 12, 16, 10, 5, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void AQueuedRunHasNoDurationAtAllRatherThanAZeroOne()
    {
        // A run waiting for an agent has a queue time and no start time. Measuring from the queue
        // time would report a nine-minute build that has not begun.
        var run = AzureDevOpsClient.ReadRun(Run("""
            {"id":9,"buildNumber":"3","status":"notStarted","queueTime":"2026-12-16T10:00:00Z"}
            """));

        Assert.Equal(RunOutcome.Waiting, run.Outcome);
        Assert.Null(run.Duration(new DateTimeOffset(2026, 12, 16, 10, 9, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void ARunWhoseDefinitionIsMissingStillReads()
    {
        var run = AzureDevOpsClient.ReadRun(Run("""{"id":7,"buildNumber":"4","status":"completed","result":"succeeded"}"""));

        Assert.Equal("", run.PipelineName);
        Assert.Equal(RunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task TheRunListAsksForTheNewestFirstAndSaysHowMany()
    {
        var stub = new StubTransport().Json($$"""{"count":1,"value":[{{FullRun}}]}""");

        var runs = await stub.Client().GetRunsAsync(top: 25);

        Assert.Single(runs);
        var url = stub.Requests[0].RequestUri!.ToString();
        Assert.Contains("build/builds?api-version=7.1", url, StringComparison.Ordinal);
        Assert.Contains("%24top=25", url, StringComparison.Ordinal);
        Assert.Contains("queryOrder=queueTimeDescending", url, StringComparison.Ordinal);
        // No definitions filter when none was asked for: an empty one is not the same as absent.
        Assert.DoesNotContain("definitions=", url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FilteringByPipelineSendsTheIdsAsOneCommaSeparatedParameter()
    {
        var stub = new StubTransport().Json("""{"count":0,"value":[]}""");

        await stub.Client().GetRunsAsync(definitionIds: [12, 19, 4]);

        Assert.Contains("definitions=12%2C19%2C4", stub.Requests[0].RequestUri!.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task PipelinesInFoldersAreNamedByTheirFolderToo()
    {
        // Two pipelines may share a name in different folders, and a filter list showing the bare
        // name twice is unusable.
        var stub = new StubTransport().Json("""
            {"count":3,"value":[
              {"id":12,"name":"nightly","path":"\\CI"},
              {"id":19,"name":"nightly","path":"\\Release\\EU"},
              {"id":4,"name":"loose","path":"\\"}
            ]}
            """);

        var definitions = await stub.Client().ListDefinitionsAsync();

        Assert.Equal(["CI / nightly", "Release\\EU / nightly", "loose"],
            definitions.Select(d => d.DisplayName));
    }
}
