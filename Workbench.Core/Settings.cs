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
    /// The local repositories the Local tab offers, as absolute paths to their roots.
    ///
    /// Roots rather than whatever folder was typed: the path is put through
    /// <see cref="LocalGit.ResolveRootAsync"/> before it is added, so a subdirectory of a
    /// repository becomes the repository and the same one cannot be in this list twice under
    /// two spellings.
    /// </summary>
    public IReadOnlyList<string> Repositories { get; init; } = [];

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

    /// <summary>
    /// Written out rather than left to the record, because a record compares each member with
    /// the default comparer and the default comparer for a list is reference equality. Two
    /// settings objects holding two equal lists of the same repositories were therefore
    /// unequal, which quietly breaks every "has anything changed?" question asked of this type -
    /// including the round-trip test, which is how it was found.
    /// </summary>
    public bool Equals(Settings? other) =>
        other is not null &&
        Azure == other.Azure &&
        Jira == other.Jira &&
        Appearance == other.Appearance &&
        WorkItemSource == other.WorkItemSource &&
        Repositories.SequenceEqual(other.Repositories);

    public override int GetHashCode() =>
        HashCode.Combine(Azure, Jira, Appearance, WorkItemSource, Repositories.Count);
}
