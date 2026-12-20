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

    /// <summary>Which tracker the work items list reads from.</summary>
    public WorkItemSourceKind WorkItemSource { get; init; } = WorkItemSourceKind.AzureDevOps;

    /// <summary>How the window is coloured. A file from before this existed reads as System.</summary>
    public AppTheme Theme { get; init; } = AppTheme.System;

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
