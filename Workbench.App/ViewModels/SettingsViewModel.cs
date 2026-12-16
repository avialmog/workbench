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

        var stored = SecretStore.LoadConnection();
        Organization = stored?.Organization ?? "";
        Project = stored?.Project ?? "";
        ServerUrl = stored?.ServerUrl ?? Connection.CloudUrl;
        TokenDescription = SecretStore.Describe();
    }

    [ObservableProperty] public partial string Organization { get; set; }
    [ObservableProperty] public partial string Project { get; set; }
    [ObservableProperty] public partial string ServerUrl { get; set; }

    /// <summary>
    /// The box the token is typed into. It is cleared the moment the token is stored, and its
    /// value is never written back from storage - there is no code path in this program that
    /// displays a stored token, only <see cref="TokenDescription"/>.
    /// </summary>
    [ObservableProperty] public partial string TokenEntry { get; set; } = "";

    [ObservableProperty] public partial string TokenDescription { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string? Confirmation { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    /// <summary>Projects found in the organization, offered once the token works.</summary>
    public ObservableCollection<string> KnownProjects { get; } = [];

    public bool HasToken => SecretStore.HasToken;

    /// <summary>
    /// Checks the connection and, only if it answers, saves it. The order matters: saving first
    /// and testing afterwards leaves a machine configured with a token that does not work, and
    /// the next start then fails somewhere less obvious than this page.
    /// </summary>
    [RelayCommand]
    private async Task TestAndSaveAsync()
    {
        Error = null;
        Confirmation = null;

        var token = string.IsNullOrWhiteSpace(TokenEntry)
            ? (SecretStore.HasToken ? SecretStore.ReadToken() : "")
            : TokenEntry.Trim();

        if (string.IsNullOrEmpty(token))
        {
            Error = "A personal access token is needed. Create one in Azure DevOps under User " +
                    "settings → Personal access tokens, with read access to Work Items and Build.";
            return;
        }

        var connection = new Connection(Organization.Trim(), Project.Trim(), ServerUrl.Trim());
        if (!connection.IsConfigured)
        {
            Error = "Fill in the organization, the project and a valid server address.";
            return;
        }

        IsBusy = true;
        try
        {
            using var probe = AzureDevOpsClient.CreateHttpClient(token);
            var client = new AzureDevOpsClient(probe, connection);

            var who = await client.WhoAmIAsync();

            // The organization answered. Now check the project, because a wrong project name is
            // a 404 on every later call and is the easier of the two mistakes to make.
            var projects = await client.ListProjectsAsync();
            KnownProjects.Clear();
            foreach (var name in projects.Select(p => p.Name).Order(StringComparer.CurrentCulture))
                KnownProjects.Add(name);

            if (!projects.Any(p => string.Equals(p.Name, connection.Project, StringComparison.OrdinalIgnoreCase)))
            {
                Error = $"Signed in as {who}, but “{connection.Project}” is not a project " +
                        $"in {connection.Organization}. Pick one from the list below.";
                return;
            }

            SecretStore.SaveToken(token);
            SecretStore.SaveConnection(connection);
            TokenEntry = "";
            TokenDescription = SecretStore.Describe();
            OnPropertyChanged(nameof(HasToken));

            session.Connect(connection, token);
            Confirmation = $"Connected as {who}.";
        }
        catch (AzureDevOpsException error)
        {
            Error = error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ForgetToken()
    {
        SecretStore.ForgetToken();
        TokenEntry = "";
        TokenDescription = SecretStore.Describe();
        OnPropertyChanged(nameof(HasToken));
        session.Disconnect();
        Confirmation = "The stored token has been deleted from this machine.";
        Error = null;
    }

    [RelayCommand]
    private void UseProject(string name)
    {
        Project = name;
    }
}
