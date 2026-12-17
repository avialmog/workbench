using System.Net;

namespace Workbench.Core.Tests;

/// <summary>
/// Atlassian issues two kinds of API token, and the difference is an address rather than a
/// permission: a token with scopes is refused on the site's own domain and must be sent to
/// https://api.atlassian.com/ex/jira/{cloudId}/ instead. These tests hold down the routing,
/// because getting it wrong produces a 401 that reads like a bad password and sends everyone
/// looking in the wrong place.
/// </summary>
public class JiraScopedTokenTests
{
    private static JiraConnection Scoped() => new(
        "https://fabrikam.atlassian.net", "dana@fabrikam.example", "FAB",
        JiraTokenKind.ScopedApiToken);

    private const string TenantInfo = """{"cloudId":"11112222-3333-4444-5555-666677778888"}""";
    private const string NoIssues = """{"issues":[]}""";

    [Fact]
    public void AnUnscopedTokenIsStillSentToTheSiteItself()
    {
        var connection = new JiraConnection("https://fabrikam.atlassian.net", "d@e.example", "FAB");

        Assert.Equal(JiraTokenKind.ApiToken, connection.TokenKind);
        Assert.Equal("https://fabrikam.atlassian.net/rest/api/3/", connection.SiteApiRoot.AbsoluteUri);
    }

    [Fact]
    public void TheGatewayRootIsBuiltFromTheCloudId()
    {
        Assert.Equal(
            "https://api.atlassian.com/ex/jira/11112222-3333-4444-5555-666677778888/rest/api/3/",
            JiraConnection.GatewayApiRoot("11112222-3333-4444-5555-666677778888").AbsoluteUri);
    }

    [Fact]
    public async Task AScopedTokenAsksTheSiteForItsCloudIdAndThenUsesTheGateway()
    {
        var stub = new StubTransport().Json(TenantInfo).Json(NoIssues);

        await stub.Jira(Scoped()).GetWorkItemsAsync(new WorkItemQuery());

        // Two calls: the cloud id lookup on the site, then the search on the gateway.
        Assert.Equal("https://fabrikam.atlassian.net/_edge/tenant_info",
            stub.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Equal(
            "https://api.atlassian.com/ex/jira/11112222-3333-4444-5555-666677778888/rest/api/3/search/jql",
            stub.Requests[1].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task TheCloudIdIsLookedUpOnceAndThenReused()
    {
        // The id does not change while the program runs, and paying a round trip for it on every
        // call would double the cost of reading a list.
        var stub = new StubTransport().Json(TenantInfo).Json(NoIssues).Json(NoIssues);
        var client = stub.Jira(Scoped());

        await client.GetWorkItemsAsync(new WorkItemQuery());
        await client.GetWorkItemsAsync(new WorkItemQuery());

        Assert.Single(stub.Requests.Where(r => r.RequestUri!.AbsolutePath == "/_edge/tenant_info"));
        Assert.Equal(3, stub.Requests.Count);
    }

    [Fact]
    public async Task ASiteThatReportsNoCloudIdSaysSoRatherThanBuildingANonsenseAddress()
    {
        var stub = new StubTransport().Json("""{"something":"else"}""");

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Jira(Scoped()).WhoAmIAsync());

        Assert.Contains("cloud id", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheBrowserAddressStaysOnTheSiteForBothKindsOfToken()
    {
        // The gateway is for the API only. Opening it in a browser is a page that does not exist,
        // so "open in browser" must not follow the API root.
        Assert.Equal("https://fabrikam.atlassian.net/browse/FAB-412",
            Scoped().IssuePage("FAB-412").AbsoluteUri);
    }

    [Fact]
    public async Task A401OnAPlainTokenSuggestsTheScopedKind()
    {
        // The failure this whole feature exists to make legible: a scoped token selected as a
        // plain one is refused by the site, and the bare message blames the credential.
        var stub = new StubTransport().Respond(HttpStatusCode.Unauthorized, """{"errorMessages":[]}""");

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Jira().WhoAmIAsync());

        Assert.Contains("with scopes", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A403OnAScopedTokenTalksAboutScopesRatherThanPermissions()
    {
        var stub = new StubTransport()
            .Json(TenantInfo)
            .Respond(HttpStatusCode.Forbidden, """{"errorMessages":[]}""");

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Jira(Scoped()).WhoAmIAsync());

        Assert.Contains("scope", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A401OnAScopedTokenPointsAtThePairingInstead()
    {
        var stub = new StubTransport()
            .Json(TenantInfo)
            .Respond(HttpStatusCode.Unauthorized, """{"errorMessages":[]}""");

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => stub.Jira(Scoped()).WhoAmIAsync());

        Assert.Contains("e-mail address", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("change the token kind", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheTokenKindSurvivesTheSettingsRoundTrip()
    {
        var settings = new Settings
        {
            Jira = new JiraConnection("https://fabrikam.atlassian.net", "d@e.example", "FAB",
                JiraTokenKind.ScopedApiToken),
        };

        var round = System.Text.Json.JsonSerializer.Deserialize<Settings>(
            System.Text.Json.JsonSerializer.Serialize(settings));

        Assert.Equal(JiraTokenKind.ScopedApiToken, round!.Jira.TokenKind);
    }
}
