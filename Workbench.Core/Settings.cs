using System.Text.Json.Serialization;

namespace Workbench.Core;

/// <summary>
/// Everything the program remembers between runs, except the two secrets.
///
/// Pipelines always come from Azure DevOps - Jira has none - so the Azure connection is kept even
/// when the work items are read from Jira, and the two halves are configured independently.
/// </summary>
public sealed record Settings
{
    public Connection Azure { get; init; } = new("", "");

    public JiraConnection Jira { get; init; } = new("", "", "");

    /// <summary>
    /// How the window looks. Saved with everything else but changed on its own: the settings page
    /// writes it the moment it is picked, because nothing about a theme needs testing first.
    /// </summary>
    public Appearance Appearance { get; init; } = new();

    /// <summary>Which tracker the work items list reads from.</summary>
    public WorkItemSourceKind WorkItemSource { get; init; } = WorkItemSourceKind.AzureDevOps;

    /// <summary>
    /// Whether the chosen work item source is ready to be used. Note that this is not the same
    /// question as whether pipelines will work: a person can read Jira issues with no Azure
    /// organization configured at all, and the pipelines tab then simply says so.
    /// </summary>
    [JsonIgnore]
    public bool WorkItemsConfigured => WorkItemSource == WorkItemSourceKind.Jira
        ? Jira.IsConfigured && SecretStore.Has(SecretStore.JiraToken)
        : Azure.IsConfigured && SecretStore.Has(SecretStore.AzureToken);

    [JsonIgnore]
    public bool PipelinesConfigured => Azure.IsConfigured && SecretStore.Has(SecretStore.AzureToken);
}
