using System.Text.Json.Serialization;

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
/// <param name="TokenKind">
/// Which of Atlassian's two kinds of API token this site is read with. The difference is not a
/// preference: it changes the address every call goes to. See <see cref="JiraTokenKind"/>.
/// </param>
public sealed record JiraConnection(
    string SiteUrl,
    string Email,
    string ProjectKey,
    JiraTokenKind TokenKind = JiraTokenKind.ApiToken)
{
    /// <summary>
    /// Version 3 of the Jira Cloud REST API. Version 2 still answers, and the difference that
    /// matters here is that v3 returns rich text as a document structure rather than as markup -
    /// which this program does not read, since it shows no descriptions.
    /// </summary>
    public const string ApiVersion = "3";

    /// <summary>
    /// The site address out of whatever was pasted, which is usually the address of a board or an
    /// issue: "https://fabrikam.atlassian.net/browse/FAB-412" is the site
    /// "https://fabrikam.atlassian.net".
    ///
    /// Only for hosts under atlassian.net, where the site is always the whole host. Jira Server
    /// and Data Center can live under a path, such as https://example.local/jira, and nothing in
    /// the address says where that path ends - so any other address is left as it was typed.
    /// </summary>
    public static string NormalizeSite(string entered)
    {
        var text = entered.Trim();
        var candidate = text.Contains("://", StringComparison.Ordinal) ? text : $"https://{text}";

        return Uri.TryCreate(candidate, UriKind.Absolute, out var url) &&
               url.Scheme is "https" or "http" &&
               url.Host.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase)
            ? $"https://{url.Host}"
            : text;
    }

    [JsonIgnore]
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ProjectKey) &&
        !string.IsNullOrWhiteSpace(Email) &&
        Uri.TryCreate(SiteUrl, UriKind.Absolute, out _);

    /// <summary>
    /// The API root for an unscoped token: the site's own domain.
    ///
    /// Not serialized, and the attribute is load-bearing rather than tidy. The settings file is
    /// written by serializing this record, and a serializer walks every public property - so with
    /// no site configured this one evaluated `new Uri("/rest/api/3/")`, which throws. Saving
    /// settings therefore crashed for anyone who had filled in Azure DevOps and left Jira blank,
    /// which is the ordinary case. Derived values are recomputed on load in any event.
    /// </summary>
    [JsonIgnore]
    public Uri SiteApiRoot => new($"{SiteUrl.TrimEnd('/')}/rest/api/{ApiVersion}/");

    /// <summary>
    /// The API root for a token with scopes: Atlassian's gateway, addressed by cloud id.
    ///
    /// A scoped token is rejected on the site's own domain, which is the single most common
    /// reason one of them returns 401 - the token is fine and the address is wrong. The cloud id
    /// is not the organization id and cannot be guessed from the site name; it is read from
    /// <see cref="TenantInfoUrl"/>.
    /// </summary>
    public static Uri GatewayApiRoot(string cloudId) =>
        new($"https://api.atlassian.com/ex/jira/{Uri.EscapeDataString(cloudId)}/rest/api/{ApiVersion}/");

    /// <summary>
    /// Where the site says what its cloud id is. Needs no credential - it is the same answer a
    /// browser gets - which is why the id is looked up rather than stored in the settings file.
    /// </summary>
    [JsonIgnore]
    public Uri TenantInfoUrl => new($"{SiteUrl.TrimEnd('/')}/_edge/tenant_info");

    /// <summary>
    /// The browser address of one issue, by its key. As with Azure DevOps this is not the API
    /// address, and building it from the API root opens a page that does not exist.
    /// </summary>
    /// <remarks>
    /// This stays on the site's domain for both kinds of token. The gateway address is for the
    /// API only; sending a person there opens a page that does not exist.
    /// </remarks>
    public Uri IssuePage(string key) =>
        new($"{SiteUrl.TrimEnd('/')}/browse/{Uri.EscapeDataString(key)}");
}
