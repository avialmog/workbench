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

        foreach (var path in stored.Repositories) Repositories.Add(new RepositoryRow(path, this));

        // Assigned last and through the backing fields' own properties, with the guard up, so
        // that reading the saved appearance does not immediately write it back and apply it.
        loadingAppearance = true;
        ThemeIndex = (int)stored.Appearance.Theme;
        AccentIndex = Math.Max(0, Array.FindIndex(Appearance.Palette, hex =>
            string.Equals(hex, stored.Appearance.SafeAccent, StringComparison.OrdinalIgnoreCase)));
        loadingAppearance = false;
    }

    // ---- appearance -------------------------------------------------------------------------

    private bool loadingAppearance;

    [ObservableProperty] public partial int ThemeIndex { get; set; }
    [ObservableProperty] public partial int AccentIndex { get; set; }

    /// <summary>Built fresh on each read, so the list follows the language like the others.</summary>
    public string[] ThemeNames => [.. ThemeKeys.Select(key => Text[key])];

    /// <summary>In the order of <see cref="ThemeChoice"/>, which is what the index means.</summary>
    internal static readonly string[] ThemeKeys =
    [
        "setThemeSystem", "setThemeLight", "setThemeDark",
        "setThemeMidnight", "setThemeForest", "setThemeSand",
    ];

    /// <summary>False for a coloured theme, which keeps its own accent whatever is chosen here.</summary>
    public bool AccentApplies => !Themes.HasOwnAccent((ThemeChoice)Math.Max(0, ThemeIndex));

    /// <summary>
    /// The swatches, as colour and name together. The name is not decoration: an accent chosen
    /// from six squares is chosen by sight, but it has to be reachable by someone using a screen
    /// reader or reading in a language whose direction reverses the row.
    /// </summary>
    public AccentOption[] Accents =>
    [
        .. Appearance.Palette.Select((hex, index) =>
            new AccentOption(hex, Text[AccentKeys[index]])),
    ];

    private static readonly string[] AccentKeys =
        ["accentBlue", "accentTeal", "accentGreen", "accentPurple", "accentOrange", "accentRed"];

    partial void OnThemeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(AccentApplies));
        SaveAppearance();
    }
    partial void OnAccentIndexChanged(int value) => SaveAppearance();

    /// <summary>
    /// Applies and writes the appearance on its own, without touching anything else in the file.
    ///
    /// It is read back from storage rather than taken from this page because this page can hold
    /// an organization that has not been tested yet, and saving the whole of it here would commit
    /// that too - the one thing <see cref="TestAndSaveAsync"/> exists to prevent.
    /// </summary>
    private void SaveAppearance()
    {
        if (loadingAppearance) return;

        var appearance = CurrentAppearance();
        Theming.Apply(appearance);
        SecretStore.SaveSettings(SecretStore.LoadSettings() with { Appearance = appearance });
    }

    private Appearance CurrentAppearance() => new(
        (ThemeChoice)Math.Clamp(ThemeIndex, 0, ThemeKeys.Length - 1),
        Appearance.Palette[Math.Clamp(AccentIndex, 0, Appearance.Palette.Length - 1)]);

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

    // ---- the local repositories -------------------------------------------------------------

    private readonly LocalGit git = new(new GitProcessRunner());

    public ObservableCollection<RepositoryRow> Repositories { get; } = [];

    [ObservableProperty] public partial string RepositoryEntry { get; set; } = "";

    [ObservableProperty] public partial string? RepositoryError { get; set; }

    public bool HasRepositories => Repositories.Count > 0;

    /// <summary>
    /// Adds a repository, having asked git whether it is one.
    ///
    /// Asked rather than guessed: looking for a .git folder gets the wrong answer for a worktree,
    /// where it is a file, and for a submodule, where it points elsewhere. Git answers with the
    /// root, so a path typed anywhere inside a repository adds the repository itself and the same
    /// one cannot arrive twice under two spellings.
    /// </summary>
    [RelayCommand]
    private async Task AddRepositoryAsync()
    {
        RepositoryError = null;
        try
        {
            var root = await git.ResolveRootAsync(RepositoryEntry.Trim());

            if (Repositories.Any(r => string.Equals(r.Path, root, StringComparison.OrdinalIgnoreCase)))
            {
                RepositoryError = Text.Format("setRepoAlreadyThere", root);
                return;
            }

            Repositories.Add(new RepositoryRow(root, this));
            RepositoryEntry = "";
            SaveRepositories();
        }
        catch (GitException error)
        {
            // Git's own sentence - "fatal: not a git repository (or any of the parent
            // directories): .git" says which folder was looked at and what was wanted.
            RepositoryError = error.Message;
        }
    }

    internal void RemoveRepository(RepositoryRow row)
    {
        // Only this list forgets the path. Nothing on disk is touched: removing a repository from
        // a picker is not a reason to go near the repository.
        Repositories.Remove(row);
        RepositoryError = null;
        SaveRepositories();
    }

    /// <summary>
    /// Writes the list on its own, on the same terms as the appearance: it is read back from
    /// storage first, so a connection typed into this page but not yet tested is not committed
    /// by a change to a different setting.
    /// </summary>
    private void SaveRepositories()
    {
        var settings = SecretStore.LoadSettings() with
        {
            Repositories = [.. Repositories.Select(r => r.Path)],
        };

        SecretStore.SaveSettings(settings);
        OnPropertyChanged(nameof(HasRepositories));

        // Through the session rather than straight to the tab, so the local tab learns about it
        // the same way every other tab learns about every other setting.
        session.Apply(settings);
    }

    /// <summary>
    /// One configured repository. A class rather than a bare string because the row carries its
    /// own remove button, and because the word on that button has to re-read when the language
    /// changes - which {app:Tr} inside a row template cannot do.
    /// </summary>
    public sealed partial class RepositoryRow(string path, SettingsViewModel owner) : ObservableObject
    {
        public string Path { get; } = path;

        public string RemoveLabel => Localization.Strings["setRepoRemove"];

        [RelayCommand]
        private void Remove() => owner.RemoveRepository(this);

        public void Retranslate() => OnPropertyChanged(nameof(RemoveLabel));
    }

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

            // Built on the session's settings so that anything this page does not show is kept,
            // with the two groups this page saves on their own read back from the page itself:
            // leaving them to the session would put back whatever they were when it last loaded.
            var settings = session.Settings with
            {
                Azure = azure,
                Jira = jira,
                WorkItemSource = source,
                Appearance = CurrentAppearance(),
                Repositories = [.. Repositories.Select(r => r.Path)],
            };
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

        // Each repository row renders its own button text, and a plain class cannot be told the
        // language changed, so every row is asked to re-read.
        foreach (var row in Repositories) row.Retranslate();

        // The token-kind names are translated, so raising them replaces the ComboBox's
        // ItemsSource - which resets its selection to -1 and writes that back through the
        // binding. The index is therefore put back after the list is raised, the same as the
        // interval and filter lists elsewhere.
        var tokenKind = JiraTokenKindIndex;
        OnPropertyChanged(nameof(JiraTokenKindNames));
        JiraTokenKindIndex = Math.Clamp(tokenKind, 0, JiraTokenKindNames.Length - 1);

        // The same for the two appearance lists, with one addition: their indexes write to the
        // settings file when they change, so the reset to -1 would save a theme nobody chose.
        // The guard is up across the swap for that reason, not only to avoid the extra work.
        loadingAppearance = true;
        var theme = ThemeIndex;
        var accent = AccentIndex;
        OnPropertyChanged(nameof(ThemeNames));
        OnPropertyChanged(nameof(Accents));
        ThemeIndex = Math.Clamp(theme, 0, ThemeNames.Length - 1);
        AccentIndex = Math.Clamp(accent, 0, Appearance.Palette.Length - 1);
        loadingAppearance = false;

        // An error or a confirmation written in the old language is not re-translated: it
        // describes something that already happened, and re-rendering it would mean keeping the
        // arguments of every message ever shown. It is cleared instead, which is honest.
        Error = null;
        Confirmation = null;
    }
}
