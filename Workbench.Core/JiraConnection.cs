namespace Workbench.Core;

/// <summary>
/// Where the Jira issues are, and which account reads them.
///
/// The API token is not here - it is in <see cref="SecretStore"/>, encrypted. The e-mail address
/// is, because Jira Cloud's basic authentication is the pair, and only one half of a pair is a
/// secret.
/// </summary>
/// <param name="SiteUrl">
/// The site, such as https://fabrikam.atlassian.net. Jira Server and Data Center sit on their own
/// host instead, which works the same way as long as the path is given in full.
/// </param>
/// <param name="Email">
/// The account the API token was created for. Jira Cloud authenticates on the pair
/// e-mail:token; a token on its own, or with the wrong address beside it, is a 401.
/// </param>
/// <param name="ProjectKey">The project key, such as FAB. Case matters to JQL.</param>
public sealed record JiraConnection(string SiteUrl, string Email, string ProjectKey)
{
    /// <summary>
    /// Version 3 of the Jira Cloud REST API. Version 2 still answers, and the difference that
    /// matters here is that v3 returns rich text as a document structure rather than as markup -
    /// which this program does not read, since it shows no descriptions.
    /// </summary>
    public const string ApiVersion = "3";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ProjectKey) &&
        !string.IsNullOrWhiteSpace(Email) &&
        Uri.TryCreate(SiteUrl, UriKind.Absolute, out _);

    public Uri ApiRoot => new($"{SiteUrl.TrimEnd('/')}/rest/api/{ApiVersion}/");

    /// <summary>
    /// The browser address of one issue, by its key. As with Azure DevOps this is not the API
    /// address, and building it from the API root opens a page that does not exist.
    /// </summary>
    public Uri IssuePage(string key) =>
        new($"{SiteUrl.TrimEnd('/')}/browse/{Uri.EscapeDataString(key)}");
}
