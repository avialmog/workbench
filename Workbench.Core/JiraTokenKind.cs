namespace Workbench.Core;

/// <summary>
/// Which of Atlassian's two kinds of API token a Jira site is read with.
///
/// This exists because the choice is not cosmetic: the two are sent to different addresses, and
/// using the wrong one produces a 401 that blames the credential rather than the address. There
/// is no reliable way to tell them apart by looking at the token - both are opaque strings - so
/// the person who created it says which it is.
/// </summary>
public enum JiraTokenKind
{
    /// <summary>
    /// The unscoped token, made with "Create API token". Sent to the site's own domain, such as
    /// https://example.atlassian.net/rest/api/3/. Carries the account's own permissions.
    /// </summary>
    ApiToken,

    /// <summary>
    /// The token made with "Create API token with scopes", which Atlassian recommends and which
    /// service accounts can only create. It is rejected on the site's domain and must go to
    /// https://api.atlassian.com/ex/jira/{cloudId}/rest/api/3/ instead, so using one means
    /// looking the cloud id up first. It also carries only the scopes it was granted, so a
    /// missing scope is a 403 on one call while the rest of the program works.
    /// </summary>
    ScopedApiToken,
}
