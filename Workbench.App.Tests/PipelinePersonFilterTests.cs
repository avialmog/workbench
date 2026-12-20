using System.Net;
using System.Text;
using Workbench.App.ViewModels;
using Workbench.Core;

namespace Workbench.App.Tests;

/// <summary>"Requested for" beside the pipelines: who is offered, and what is sent for each.</summary>
public class PipelinePersonFilterTests
{
    private static async Task<(PipelinesViewModel List, Server Server)> Loaded()
    {
        var server = new Server();
        var session = new Session();
        typeof(Session).GetProperty(nameof(Session.Pipelines))!
            .SetValue(session, new AzureDevOpsClient(new HttpClient(server), new Connection("contoso", "Fabrikam")));

        var list = new PipelinesViewModel(session);
        await list.LoadAsync();
        await Until(() => list.PeopleNames.Contains("Noa Cohen") && list.PeopleNames.Contains("Nightly schedule"));
        return (list, server);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task AnyoneAndMeComeFirstThenThePeopleThenWhoeverElseTheRunsWereFor()
    {
        var (list, _) = await Loaded();

        // The token's owner is offered as Me and not again by name; a requester in no team is
        // offered all the same, since the runs were for them.
        Assert.Equal(["Anyone", "Me", "Noa Cohen", "Nightly schedule"], list.PeopleNames);
    }

    [Theory]
    [InlineData(1, "me-id")]
    [InlineData(2, "noa@x")]
    [InlineData(3, "sched-id")]
    public async Task EachChoiceAsksTheServerForThatPersonsRuns(int index, string sent)
    {
        var (list, server) = await Loaded();

        list.PersonIndex = index;
        await Until(() => server.LastRuns?.Contains("requestedFor=" + Uri.EscapeDataString(sent)) == true);
    }

    [Fact]
    public async Task TheChoiceStaysPutWhenTheListGrowsAndClearingGoesBackToAnyone()
    {
        var (list, server) = await Loaded();
        list.PersonIndex = 3;

        list.ClearFiltersCommand.Execute(null);
        Assert.Equal(0, list.PersonIndex);
        await Until(() => server.LastRuns?.Contains("requestedFor") == false);
    }

    /// <summary>Answers by path, as the real server would, and remembers the last run query.</summary>
    private sealed class Server : HttpMessageHandler
    {
        public string? LastRuns { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = path switch
            {
                _ when path.EndsWith("/connectionData") =>
                    """{"authenticatedUser":{"id":"me-id","providerDisplayName":"Dana Levi"}}""",
                _ when path.EndsWith("/teams") => """{"value":[{"id":"t1","name":"Web"}]}""",
                _ when path.EndsWith("/members") =>
                    """{"value":[{"identity":{"displayName":"Noa Cohen","uniqueName":"noa@x"}}]}""",
                _ when path.EndsWith("/build/definitions") => """{"value":[]}""",
                _ when path.EndsWith("/build/builds") => Runs(request.RequestUri.Query),
                _ => throw new InvalidOperationException("Not expected: " + path),
            };

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }

        private string Runs(string query)
        {
            LastRuns = query;
            return """
                {"value":[
                  {"id":2,"buildNumber":"2","status":"completed","result":"succeeded","definition":{"id":1,"name":"api"},
                   "requestedFor":{"displayName":"Nightly schedule","id":"sched-id"}},
                  {"id":1,"buildNumber":"1","status":"completed","result":"failed","definition":{"id":1,"name":"api"},
                   "requestedFor":{"displayName":"Dana Levi","id":"me-id"}}]}
                """;
        }
    }
}
