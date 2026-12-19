using System.Text.Json.Serialization;

namespace Workbench.Core;

/// <summary>
/// Where to look and what to call it. The personal access token is deliberately not here: it
/// lives in <see cref="SecretStore"/>, encrypted, so the settings can be written to a plain file
/// and read in a text editor.
///
/// That file is not nothing, though - alongside this it holds the Jira account's e-mail address,
/// which is half of that tracker's credential and a personal detail besides. It is configuration
/// rather than a secret, but it is not something to paste into a bug report unread.
/// </summary>
/// <param name="Organization">
/// The organization name as it appears in the URL - "contoso" in https://dev.azure.com/contoso -
/// or, for a collection on Azure DevOps Server, the collection name.
/// </param>
/// <param name="Project">The team project. Work items and pipelines are both project-scoped.</param>
/// <param name="ServerUrl">
/// The host. Azure DevOps Services is https://dev.azure.com; an on-premises server is something
/// like https://tfs.contoso.local/tfs. Stored rather than assumed because the two differ only
/// here and the rest of the client is identical.
/// </param>
public sealed record Connection(string Organization, string Project, string ServerUrl = Connection.CloudUrl)
{
    public const string CloudUrl = "https://dev.azure.com";

    /// <summary>
    /// 7.1 is the newest version that both Azure DevOps Services and Azure DevOps Server 2022
    /// answer. 7.2 exists only as a preview on the hosted service, and asking for a preview
    /// version from a server that does not have it is a 400, not a fallback.
    /// </summary>
    public const string ApiVersion = "7.1";

    /// <summary>
    /// The same version, asked for as a preview. Not every resource reaches general
    /// availability at the version the rest of the API has: a server will answer most of 7.1
    /// plainly and then refuse one resource with "the requested version 7.1 of the resource is
    /// under preview", which is a 400 and not a fallback. The client retries that one resource
    /// with this and remembers it, so the suffix is sent where the server asked for it and
    /// nowhere else - a preview version can itself be refused once its resource has gone GA.
    ///
    /// The revision is deliberately left off. "7.1-preview" means the newest preview of
    /// whichever resource it is addressed to, which is the right request to make when the only
    /// thing known is that the released version was declined.
    /// </summary>
    public const string PreviewApiVersion = ApiVersion + "-preview";

    [JsonIgnore]
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Organization) &&
        !string.IsNullOrWhiteSpace(Project) &&
        Uri.TryCreate(ServerUrl, UriKind.Absolute, out _);

    /// <summary>The project-scoped API root, with a trailing slash.</summary>
    [JsonIgnore]
    public Uri ProjectRoot => new($"{ServerUrl.TrimEnd('/')}/{Escape(Organization)}/{Escape(Project)}/_apis/");

    /// <summary>The organization-scoped API root, for the project list.</summary>
    [JsonIgnore]
    public Uri OrganizationRoot => new($"{ServerUrl.TrimEnd('/')}/{Escape(Organization)}/_apis/");

    /// <summary>
    /// The web address of one work item, for the "open in browser" command. This is the only
    /// place in the client that builds a non-API URL, and the path differs from the API's.
    /// </summary>
    public Uri WorkItemPage(int id) =>
        new($"{ServerUrl.TrimEnd('/')}/{Escape(Organization)}/{Escape(Project)}/_workitems/edit/{id}");

    public Uri BuildPage(int id) =>
        new($"{ServerUrl.TrimEnd('/')}/{Escape(Organization)}/{Escape(Project)}/_build/results?buildId={id}");

    /// <summary>
    /// The web address of one pull request. This one needs the repository's <em>name</em>, not
    /// its id - the web interface routes pull requests under the repository they belong to, and
    /// the id is what the API takes. A list of pull requests that did not carry the repository
    /// name along could not be linked at all.
    /// </summary>
    public Uri PullRequestPage(string repository, int id) =>
        new($"{ServerUrl.TrimEnd('/')}/{Escape(Organization)}/{Escape(Project)}/_git/{Escape(repository)}/pullrequest/{id}");

    private static string Escape(string segment) => Uri.EscapeDataString(segment.Trim());
}
