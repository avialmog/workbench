using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Workbench.Core;

namespace Workbench.App.ViewModels;

public partial class SettingsViewModel : ViewModelBase
{
    private readonly Session session;

    public SettingsViewModel(Session session)
    {
        this.session = session;

        var stored = SecretStore.LoadSettings();
        Organization = stored.Azure.Organization;
        Project = stored.Azure.Project;
        ServerUrl = string.IsNullOrEmpty(stored.Azure.ServerUrl) ? Connection.CloudUrl : stored.Azure.ServerUrl;
        JiraSite = stored.Jira.SiteUrl;
        JiraEmail = stored.Jira.Email;
        JiraProjectKey = stored.Jira.ProjectKey;
        SourceIndex = (int)stored.WorkItemSource;
    }

    // ---- where the work items come from -----------------------------------------------------

    public string[] SourceNames { get; } = ["Azure DevOps", "Jira"];

    [ObservableProperty] public partial int SourceIndex { get; set; }

    public bool UsesJira => SourceIndex == (int)WorkItemSourceKind.Jira;

    partial void OnSourceIndexChanged(int value) => OnPropertyChanged(nameof(UsesJira));

    // ---- Azure DevOps -----------------------------------------------------------------------

    [ObservableProperty] public partial string Organization { get; set; }
    [ObservableProperty] public partial string Project { get; set; }
    [ObservableProperty] public partial string ServerUrl { get; set; }

    /// <summary>
    /// The box a token is typed into. It is cleared the moment the token is stored, and no value
    /// is ever written back into it from storage - there is no code path in this program that
    /// displays a stored token, only its description.
    /// </summary>
    [ObservableProperty] public partial string AzureTokenEntry { get; set; } = "";

    // ---- Jira -------------------------------------------------------------------------------

    [ObservableProperty] public partial string JiraSite { get; set; }
    [ObservableProperty] public partial string JiraEmail { get; set; }
    [ObservableProperty] public partial string JiraProjectKey { get; set; }
    [ObservableProperty] public partial string JiraTokenEntry { get; set; } = "";

    // ---- what the page reports --------------------------------------------------------------

    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string? Confirmation { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    public ObservableCollection<string> KnownProjects { get; } = [];

    public string AzureTokenDescription => SecretStore.Describe(SecretStore.AzureToken);
    public string JiraTokenDescription => SecretStore.Describe(SecretStore.JiraToken);
    public bool HasAzureToken => SecretStore.Has(SecretStore.AzureToken);
    public bool HasJiraToken => SecretStore.Has(SecretStore.JiraToken);

    /// <summary>
    /// Checks every connection that has been filled in, and saves only if each one answers.
    ///
    /// The order matters: saving first and testing afterwards leaves a machine configured with a
    /// credential that does not work, and the next start then fails somewhere less obvious than
    /// this page. Both trackers are checked in one go so that a person who uses both is told
    /// about both problems at once rather than one per attempt.
    /// </summary>
    [RelayCommand]
    private async Task TestAndSaveAsync()
    {
        Error = null;
        Confirmation = null;
        IsBusy = true;
        try
        {
            var azure = new Connection(Organization.Trim(), Project.Trim(), ServerUrl.Trim());
            var jira = new JiraConnection(JiraSite.Trim(), JiraEmail.Trim(), JiraProjectKey.Trim());
            var source = (WorkItemSourceKind)SourceIndex;

            var azureToken = Pick(AzureTokenEntry, SecretStore.AzureToken);
            var jiraToken = Pick(JiraTokenEntry, SecretStore.JiraToken);

            // Azure DevOps is wanted if it is filled in at all: it is the only source of
            // pipelines, so it is checked even when the work items come from Jira.
            var wantAzure = azure.IsConfigured || azureToken.Length > 0;
            var wantJira = source == WorkItemSourceKind.Jira || jira.IsConfigured || jiraToken.Length > 0;

            if (!wantAzure && !wantJira)
            {
                Error = "Fill in at least one tracker.";
                return;
            }

            var greetings = new System.Collections.Generic.List<string>();

            if (wantAzure)
            {
                var who = await CheckAzureAsync(azure, azureToken);
                if (who is null) return;
                greetings.Add($"Azure DevOps as {who}");
            }

            if (wantJira)
            {
                var who = await CheckJiraAsync(jira, jiraToken);
                if (who is null) return;
                greetings.Add($"Jira as {who}");
            }

            if (azureToken.Length > 0) SecretStore.Save(SecretStore.AzureToken, azureToken);
            if (jiraToken.Length > 0) SecretStore.Save(SecretStore.JiraToken, jiraToken);

            var settings = new Settings { Azure = azure, Jira = jira, WorkItemSource = source };
            SecretStore.SaveSettings(settings);

            AzureTokenEntry = "";
            JiraTokenEntry = "";
            NoteTokensChanged();

            session.Apply(settings);
            Confirmation = "Connected to " + string.Join(" and ", greetings) + ".";
        }
        catch (TrackerException error)
        {
            Error = error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Returns the display name, or null having set <see cref="Error"/>.</summary>
    private async Task<string?> CheckAzureAsync(Connection connection, string token)
    {
        if (token.Length == 0)
        {
            Error = "An Azure DevOps personal access token is needed. Create one under User " +
                    "settings → Personal access tokens, with read access to Work Items and Build.";
            return null;
        }

        if (!connection.IsConfigured)
        {
            Error = "Fill in the Azure DevOps organization, project and server address.";
            return null;
        }

        using var probe = AzureDevOpsClient.CreateHttpClient(token);
        var client = new AzureDevOpsClient(probe, connection);
        var who = await client.WhoAmIAsync();

        // The organization answered. Now check the project, because a wrong project name is a
        // 404 on every later call and is the easier of the two mistakes to make.
        var projects = await client.ListProjectsAsync();
        KnownProjects.Clear();
        foreach (var name in projects.Select(p => p.Name).Order(StringComparer.CurrentCulture))
            KnownProjects.Add(name);

        if (!projects.Any(p => string.Equals(p.Name, connection.Project, StringComparison.OrdinalIgnoreCase)))
        {
            Error = $"Signed in to Azure DevOps as {who}, but “{connection.Project}” is not " +
                    $"a project in {connection.Organization}. Pick one from the list below.";
            return null;
        }

        return who;
    }

    private async Task<string?> CheckJiraAsync(JiraConnection connection, string token)
    {
        if (token.Length == 0)
        {
            Error = "A Jira API token is needed. Create one at id.atlassian.com under Security " +
                    "→ API tokens, and use it with the e-mail address of the same account.";
            return null;
        }

        if (!connection.IsConfigured)
        {
            Error = "Fill in the Jira site, your e-mail address and the project key.";
            return null;
        }

        using var probe = JiraClient.CreateHttpClient(connection.Email, token);
        var client = new JiraClient(probe, connection);
        var who = await client.WhoAmIAsync();

        // The site and credential are good. Check the project key too, for the same reason as
        // above: a wrong key is not an error, it is an empty list for ever.
        var types = await client.ListTypesAsync();
        if (types.Count == 0)
        {
            Error = $"Signed in to Jira as {who}, but project “{connection.ProjectKey}” " +
                    "has no issue types visible to this account. Check the key, which is the " +
                    "short prefix on the issues themselves, such as FAB in FAB-412.";
            return null;
        }

        return who;
    }

    /// <summary>The newly typed token, else the stored one, else empty.</summary>
    private static string Pick(string entry, string name) =>
        !string.IsNullOrWhiteSpace(entry) ? entry.Trim()
        : SecretStore.Has(name) ? SecretStore.Read(name)
        : "";

    [RelayCommand]
    private void ForgetAzureToken() => Forget(SecretStore.AzureToken, "Azure DevOps");

    [RelayCommand]
    private void ForgetJiraToken() => Forget(SecretStore.JiraToken, "Jira");

    private void Forget(string name, string label)
    {
        SecretStore.Forget(name);
        AzureTokenEntry = "";
        JiraTokenEntry = "";
        NoteTokensChanged();
        session.Apply(SecretStore.LoadSettings());
        Confirmation = $"The stored {label} token has been deleted from this machine.";
        Error = null;
    }

    private void NoteTokensChanged()
    {
        OnPropertyChanged(nameof(AzureTokenDescription));
        OnPropertyChanged(nameof(JiraTokenDescription));
        OnPropertyChanged(nameof(HasAzureToken));
        OnPropertyChanged(nameof(HasJiraToken));
    }

    [RelayCommand]
    private void UseProject(string name) => Project = name;
}
