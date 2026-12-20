using System.Net;
using System.Text;

namespace Workbench.Core.Tests;

/// <summary>
/// Answers requests from a script instead of from a server, and records what was asked.
///
/// What this can and cannot prove is worth being plain about. The payloads these tests feed it
/// are written from Microsoft's published response schemas, not captured from a live
/// organization, so they establish that the client reads the documented shape correctly and that
/// its chunking, ordering and error handling behave - not that any particular server answers in
/// exactly this shape. The first real connection is what settles that, which is why the client
/// reports the server's own error text rather than a message of its own.
/// </summary>
public sealed class StubTransport : HttpMessageHandler
{
    private readonly Queue<(HttpStatusCode Status, string Body, string MediaType)> answers = new();

    public List<HttpRequestMessage> Requests { get; } = [];
    public List<string> Bodies { get; } = [];

    public StubTransport Json(string body)
    {
        answers.Enqueue((HttpStatusCode.OK, body, "application/json"));
        return this;
    }

    public StubTransport Respond(HttpStatusCode status, string body, string mediaType = "application/json")
    {
        answers.Enqueue((status, body, mediaType));
        return this;
    }

    /// <summary>
    /// A 302 to somewhere, answered with the HTML body a real redirect carries. The client does
    /// not follow it - this stub would not follow it either, which is the point: before the
    /// client stopped following redirects, the response the application saw came from the
    /// sign-in host and not from here.
    /// </summary>
    public StubTransport Redirect(string location)
    {
        redirects.Enqueue(location);
        answers.Enqueue((HttpStatusCode.Redirect, "<html><head><title>Object moved</title></head></html>", "text/html"));
        return this;
    }

    private readonly Queue<string> redirects = new();

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        Bodies.Add(request.Content is null
            ? ""
            : await request.Content.ReadAsStringAsync(cancellationToken));

        if (answers.Count == 0)
            throw new InvalidOperationException(
                $"The stub was asked for {request.RequestUri} with nothing left to answer with.");

        var (status, body, mediaType) = answers.Dequeue();
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, mediaType),
        };

        if (status == HttpStatusCode.Redirect && redirects.Count > 0)
            response.Headers.Location = new Uri(redirects.Dequeue());

        return response;
    }

    public AzureDevOpsClient Client(Connection? connection = null) => new(
        new HttpClient(this),
        connection ?? new Connection("contoso", "Fabrikam"));

    public JiraClient Jira(JiraConnection? connection = null) => new(
        new HttpClient(this),
        connection ?? new JiraConnection("https://fabrikam.atlassian.net", "dana@fabrikam.example", "FAB"));
}
