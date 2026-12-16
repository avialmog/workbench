using System;
using System.Net.Http;
using Workbench.Core;

namespace Workbench.App;

/// <summary>
/// The live connections, shared by the tabs.
///
/// There are two, and they are deliberately independent: pipelines always come from Azure DevOps,
/// because Jira has none, while the work items come from whichever tracker is chosen. So a person
/// can read Jira issues with no Azure organization configured at all - the pipelines tab then
/// says it has nothing to show, and the work items tab is unaffected.
///
/// <see cref="Changed"/> fires on every reconfiguration. A tab that was showing rows from the old
/// tracker clears them rather than leaving them to be mistaken for the new one's.
/// </summary>
public sealed class Session
{
    private HttpClient? azureHttp;
    private HttpClient? jiraHttp;

    public Settings Settings { get; private set; } = new();

    /// <summary>Whichever tracker the work items list is reading from, or null when unconfigured.</summary>
    public IWorkItemSource? WorkItems { get; private set; }

    /// <summary>Always Azure DevOps, or null when no organization is configured.</summary>
    public AzureDevOpsClient? Pipelines { get; private set; }

    public event EventHandler? Changed;

    public bool HasWorkItems => WorkItems is not null;
    public bool HasPipelines => Pipelines is not null;

    public string WorkItemsLabel => WorkItems switch
    {
        JiraClient jira => $"Jira {jira.Connection.ProjectKey}",
        AzureDevOpsClient azure => $"{azure.Connection.Organization} / {azure.Connection.Project}",
        _ => Localization.Strings["headerNotConnected"],
    };

    /// <summary>
    /// Rebuilds both clients from the settings and whatever tokens are stored.
    ///
    /// Each HttpClient is replaced rather than reused, because its Basic header carries the old
    /// credential and a reused one would keep sending it after the person changed it.
    /// </summary>
    public void Apply(Settings settings)
    {
        Settings = settings;

        azureHttp?.Dispose();
        azureHttp = null;
        Pipelines = null;

        if (settings.Azure.IsConfigured && SecretStore.Has(SecretStore.AzureToken))
        {
            azureHttp = AzureDevOpsClient.CreateHttpClient(SecretStore.Read(SecretStore.AzureToken));
            Pipelines = new AzureDevOpsClient(azureHttp, settings.Azure);
        }

        jiraHttp?.Dispose();
        jiraHttp = null;

        if (settings.WorkItemSource == WorkItemSourceKind.Jira)
        {
            WorkItems = null;
            if (settings.Jira.IsConfigured && SecretStore.Has(SecretStore.JiraToken))
            {
                jiraHttp = JiraClient.CreateHttpClient(
                    settings.Jira.Email, SecretStore.Read(SecretStore.JiraToken));
                WorkItems = new JiraClient(jiraHttp, settings.Jira);
            }
        }
        else
        {
            // The same client object serves both halves when the source is Azure DevOps. One
            // connection, one token, one HttpClient - not two of each pointed at one server.
            WorkItems = Pipelines;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads what is on disk and connects from it. Called once at startup.</summary>
    public bool Restore()
    {
        Apply(SecretStore.LoadSettings());
        return HasWorkItems || HasPipelines;
    }
}
