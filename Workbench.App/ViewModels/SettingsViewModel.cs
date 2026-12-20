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
        JiraTokenKindIndex = (int)stored.Jira.TokenKind;
        SourceIndex = (int)stored.WorkItemSource;
        ThemeIndex = (int)Themes.Current;
    }

    // ---- appearance -------------------------------------------------------------------------

    /// <summary>Built fresh on each read, so it follows the language.</summary>
    public string[] ThemeNames => NamesOfThemes();

    internal static string[] NamesOfThemes() =>
        [.. Enum.GetValues<AppTheme>().Select(theme => Localization.Strings["theme" + theme])];

    [ObservableProperty] public partial int ThemeIndex { get; set; }

    /// <summary>
    /// Applied and saved at once, unlike the rest of this page: there is nothing to test, and a
    /// theme is chosen by looking at it. The -1 is a ComboBox whose list is being replaced.
    /// </summary>
    partial void OnThemeIndexChanged(int value)
    {
        if (value < 0 || (AppTheme)value == Themes.Current) return;
        session.UseTheme((AppTheme)value);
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

    /// <summary>
    /// Which kind of token the Jira box holds, asked for rather than guessed because the two are
    /// both opaque strings and the wrong guess fails as a 401 blaming the credential.
    /// </summary>
    [ObservableProperty] public partial int JiraTokenKindIndex { get; set; }

    /// <summary>
    /// Built fresh on each read rather than stored, so it follows the language like every other
    /// list on this page.
    /// </summary>
    public string[] JiraTokenKindNames =>
        [Text["setJiraTokenPlain"], Text["setJiraTokenScoped"]];

    public bool UsesScopedJiraToken =>
        JiraTokenKindIndex == (int)JiraTokenKind.ScopedApiToken;

    partial void OnJiraTokenKindIndexChanged(int value) =>
        OnPropertyChanged(nameof(UsesScopedJiraToken));

    // ---- what the page reports --------------------------------------------------------------

    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string? Confirmation { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    public ObservableCollection<string> KnownProjects { get; } = [];

    /// <summary>
    /// "none stored" is this program's phrase and is translated; the "20 characters, ending
    /// …dddd" form comes from Core, which knows nothing about languages and should not - it is
    /// a token store, not an interface.
    /// </summary>
    public string AzureTokenDescription => Describe(SecretStore.AzureToken);
    public string JiraTokenDescription => Describe(SecretStore.JiraToken);

    private string Describe(string name) =>
        SecretStore.Has(name) ? SecretStore.Describe(name) : Text["setNoneStored"];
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
            // Put back in the box, so that what is tested and saved is what the page shows.
            JiraSite = JiraConnection.NormalizeSite(JiraSite);

            var azure = new Connection(Organization.Trim(), Project.Trim(), ServerUrl.Trim());
            var jira = new JiraConnection(JiraSite, JiraEmail.Trim(), JiraProjectKey.Trim(),
                (JiraTokenKind)Math.Clamp(JiraTokenKindIndex, 0, 1));
            var source = (WorkItemSourceKind)SourceIndex;

            var azureToken = Pick(AzureTokenEntry, SecretStore.AzureToken);
            var jiraToken = Pick(JiraTokenEntry, SecretStore.JiraToken);

            // Azure DevOps is wanted if it is filled in at all: it is the only source of
            // pipelines, so it is checked even when the work items come from Jira.
            var wantAzure = azure.IsConfigured || azureToken.Length > 0;
            var wantJira = source == WorkItemSourceKind.Jira || jira.IsConfigured || jiraToken.Length > 0;

            if (!wantAzure && !wantJira)
            {
                Error = Text["setErrorNoTrackers"];
                return;
            }

            var greetings = new System.Collections.Generic.List<string>();

            if (wantAzure)
            {
                var who = await CheckAzureAsync(azure, azureToken);
                if (who is null) return;
                greetings.Add(Text.Format("setAsAzure", who));
            }

            if (wantJira)
            {
                var who = await CheckJiraAsync(jira, jiraToken);
                if (who is null) return;
                greetings.Add(Text.Format("setAsJira", who));
            }

            if (azureToken.Length > 0) SecretStore.Save(SecretStore.AzureToken, azureToken);
            if (jiraToken.Length > 0) SecretStore.Save(SecretStore.JiraToken, jiraToken);

            var settings = session.Settings with { Azure = azure, Jira = jira, WorkItemSource = source };
            SecretStore.SaveSettings(settings);

            AzureTokenEntry = "";
            JiraTokenEntry = "";
            NoteTokensChanged();

            session.Apply(settings);
            Confirmation = Text.Format("setConnectedTo", string.Join(" + ", greetings));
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
            Error = Text["setErrorNoAzureToken"];
            return null;
        }

        if (!connection.IsConfigured)
        {
            Error = Text["setErrorAzureIncomplete"];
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
            Error = Text.Format("setErrorWrongProject", who, connection.Project, connection.Organization);
            return null;
        }

        return who;
    }

    private async Task<string?> CheckJiraAsync(JiraConnection connection, string token)
    {
        if (token.Length == 0)
        {
            Error = Text["setErrorNoJiraToken"];
            return null;
        }

        if (!connection.IsConfigured)
        {
            Error = Text["setErrorJiraIncomplete"];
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
            Error = Text.Format("setErrorWrongKey", who, connection.ProjectKey);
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
        Confirmation = Text.Format("setForgotten", label);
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

    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        NoteTokensChanged();

        // The token-kind names are translated, so raising them replaces the ComboBox's
        // ItemsSource - which resets its selection to -1 and writes that back through the
        // binding. The index is therefore put back after the list is raised, the same as the
        // interval and filter lists elsewhere.
        var tokenKind = JiraTokenKindIndex;
        OnPropertyChanged(nameof(JiraTokenKindNames));
        JiraTokenKindIndex = Math.Clamp(tokenKind, 0, JiraTokenKindNames.Length - 1);

        var theme = ThemeIndex;
        OnPropertyChanged(nameof(ThemeNames));
        ThemeIndex = theme;

        // An error or a confirmation written in the old language is not re-translated: it
        // describes something that already happened, and re-rendering it would mean keeping the
        // arguments of every message ever shown. It is cleared instead, which is honest.
        Error = null;
        Confirmation = null;
    }
}
