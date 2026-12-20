using System.Net;

namespace Workbench.Core.Tests;

/// <summary>
/// The site address is the setting people get wrong, usually by pasting the page they have open.
/// These hold down what is trimmed, what is deliberately left alone, and what a wrong one says.
/// </summary>
public class JiraSiteTests
{
    [Theory]
    [InlineData("https://fabrikam.atlassian.net")]
    [InlineData("https://fabrikam.atlassian.net/")]
    [InlineData("  https://fabrikam.atlassian.net/browse/FAB-412  ")]
    [InlineData("https://fabrikam.atlassian.net/jira/software/projects/FAB/boards/1?filter=x#top")]
    [InlineData("http://Fabrikam.atlassian.net/jira")]
    [InlineData("fabrikam.atlassian.net/browse/FAB-412")]
    public void APastedCloudLinkIsCutDownToItsSite(string entered) =>
        Assert.Equal("https://fabrikam.atlassian.net", JiraConnection.NormalizeSite(entered));

    [Theory]
    [InlineData("")]
    [InlineData("fabrikam")]
    [InlineData("https://example.local/jira")]
    [InlineData("http://example.local:8080/jira")]
    [InlineData("https://atlassian.net.example.com/jira")]
    public void AnythingElseIsLeftAsTyped(string entered) =>
        Assert.Equal(entered, JiraConnection.NormalizeSite(entered));

    [Fact]
    public async Task ASiteThatDoesNotExistIsBlamedOnTheAddress()
    {
        // What Atlassian answers for a name no site has, read from the real service.
        var stub = new StubTransport().Respond(HttpStatusCode.NotFound,
            """{"errorMessage": "Site temporarily unavailable", "errorCode": "OTHER"}""");

        var error = await Assert.ThrowsAsync<TrackerException>(() => stub.Jira().WhoAmIAsync());

        Assert.Contains("no Jira site at fabrikam.atlassian.net", error.Message);
    }

    [Fact]
    public async Task AWrongProjectKeyStillSaysWhatJiraSaid()
    {
        var stub = new StubTransport().Respond(HttpStatusCode.NotFound,
            """{"errorMessages":["No project could be found with key 'FAB'."],"errors":{}}""");

        var error = await Assert.ThrowsAsync<TrackerException>(() => stub.Jira().ListTypesAsync());

        Assert.Equal("404: No project could be found with key 'FAB'.", error.Message);
    }

    [Fact]
    public async Task AGatewayRefusalDoesNotBlameTheSite()
    {
        var stub = new StubTransport()
            .Json("""{"cloudId":"11112222-3333-4444-5555-666677778888"}""")
            .Respond(HttpStatusCode.NotFound, "");

        var error = await Assert.ThrowsAsync<TrackerException>(() => stub.Jira(new JiraConnection(
            "https://fabrikam.atlassian.net", "dana@fabrikam.example", "FAB",
            JiraTokenKind.ScopedApiToken)).WhoAmIAsync());

        Assert.DoesNotContain("no Jira site", error.Message);
    }
}
