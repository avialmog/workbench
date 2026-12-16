namespace Workbench.Core.Tests;

/// <summary>
/// The token store. The DPAPI half runs only on Windows and is skipped, not passed, anywhere
/// else, so a green run on another platform does not claim to have checked it.
/// </summary>
public class SecretStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(
        Path.GetTempPath(), "workbench-tests-" + Guid.NewGuid().ToString("n")[..8]);
    private readonly string previous;

    public SecretStoreTests()
    {
        previous = SecretStore.Directory;
        SecretStore.Directory = directory;
    }

    public void Dispose()
    {
        SecretStore.Directory = previous;
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void TheSettingsFileHoldsNeitherToken()
    {
        SecretStore.SaveSettings(new Settings
        {
            Azure = new Connection("contoso", "Fabrikam"),
            Jira = new JiraConnection("https://fabrikam.atlassian.net", "dana@fabrikam.example", "FAB"),
            WorkItemSource = WorkItemSourceKind.Jira,
        });

        if (OperatingSystem.IsWindows())
        {
            SecretStore.Save(SecretStore.AzureToken, "pat-aaaabbbbccccdddd");
            SecretStore.Save(SecretStore.JiraToken, "jira-eeeeffffgggghhhh");
        }

        var settings = File.ReadAllText(Path.Combine(directory, "settings.json"));

        Assert.Contains("contoso", settings, StringComparison.Ordinal);
        Assert.Contains("FAB", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("pat-", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("jira-e", settings, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsSurviveARoundTripIncludingTheChoiceOfTracker()
    {
        var settings = new Settings
        {
            Azure = new Connection("contoso", "Big Project", "https://tfs.local/tfs"),
            Jira = new JiraConnection("https://fabrikam.atlassian.net", "dana@fabrikam.example", "FAB"),
            WorkItemSource = WorkItemSourceKind.Jira,
        };
        SecretStore.SaveSettings(settings);

        var loaded = SecretStore.LoadSettings();

        Assert.Equal(settings.Azure, loaded.Azure);
        Assert.Equal(settings.Jira, loaded.Jira);
        Assert.Equal(WorkItemSourceKind.Jira, loaded.WorkItemSource);
    }

    [Fact]
    public void AHandEditedSettingsFileThatNoLongerParsesDoesNotStopTheProgramStarting()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "settings.json"), "{ not json");

        // Defaults, not a throw: the settings page comes up blank and can be filled in again.
        Assert.Equal(WorkItemSourceKind.AzureDevOps, SecretStore.LoadSettings().WorkItemSource);
    }

    [Fact]
    public void NoSettingsFileIsNotAnError()
    {
        Assert.False(SecretStore.LoadSettings().Azure.IsConfigured);
    }

    [Fact]
    public void ASecretNameThatIsNotOneOfTheTwoIsRefused()
    {
        // The name reaches a file path. Trusting it would let "..\\..\\somewhere" out of the
        // directory, so only the two constants are accepted.
        Assert.Throws<ArgumentException>(() => SecretStore.Has(@"..\..\elsewhere"));
        Assert.Throws<ArgumentException>(() => SecretStore.Save("made-up", "x"));
    }

    [WindowsFact]
    public void EachTokenComesBackOutOfDpapiUnchanged()
    {
        SecretStore.Save(SecretStore.AzureToken, "  pat-aaaabbbbccccdddd  ");
        SecretStore.Save(SecretStore.JiraToken, "jira-eeeeffffgggghhhh");

        // Trimmed: a token pasted out of a browser often carries whitespace, and a trailing
        // newline in a Basic header is a 401 with no explanation.
        Assert.Equal("pat-aaaabbbbccccdddd", SecretStore.Read(SecretStore.AzureToken));
        Assert.Equal("jira-eeeeffffgggghhhh", SecretStore.Read(SecretStore.JiraToken));
    }

    [WindowsFact]
    public void TheTwoTokensAreKeptApartSoForgettingOneLeavesTheOther()
    {
        SecretStore.Save(SecretStore.AzureToken, "pat-aaaabbbbccccdddd");
        SecretStore.Save(SecretStore.JiraToken, "jira-eeeeffffgggghhhh");

        SecretStore.Forget(SecretStore.JiraToken);

        Assert.True(SecretStore.Has(SecretStore.AzureToken));
        Assert.False(SecretStore.Has(SecretStore.JiraToken));
        Assert.Equal("pat-aaaabbbbccccdddd", SecretStore.Read(SecretStore.AzureToken));
    }

    [WindowsFact]
    public void WhatIsOnDiskIsNotTheToken()
    {
        SecretStore.Save(SecretStore.AzureToken, "pat-aaaabbbbccccdddd");

        var bytes = File.ReadAllBytes(Path.Combine(directory, "azure-devops.secret"));

        Assert.DoesNotContain("pat-aaaabbbbccccdddd",
            System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.True(bytes.Length > 20);
    }

    [WindowsFact]
    public void TheDescriptionIsEnoughToTellTwoTokensApartAndNotEnoughToUseEither()
    {
        SecretStore.Save(SecretStore.AzureToken, "pat-aaaabbbbccccdddd");

        var described = SecretStore.Describe(SecretStore.AzureToken);

        Assert.Equal("20 characters, ending …dddd", described);
        Assert.DoesNotContain("pat-aaaabbbb", described, StringComparison.Ordinal);
    }

    [WindowsFact]
    public void ForgettingATokenRemovesItsFile()
    {
        SecretStore.Save(SecretStore.AzureToken, "pat-aaaabbbbccccdddd");
        SecretStore.Forget(SecretStore.AzureToken);

        Assert.False(SecretStore.Has(SecretStore.AzureToken));
        Assert.Equal("none stored", SecretStore.Describe(SecretStore.AzureToken));
        Assert.Throws<InvalidOperationException>(() => SecretStore.Read(SecretStore.AzureToken));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankTokenIsRefusedBeforeItReachesDisk(string token)
    {
        Assert.Throws<ArgumentException>(() => SecretStore.Save(SecretStore.AzureToken, token));
        Assert.False(SecretStore.Has(SecretStore.AzureToken));
    }
}

/// <summary>A fact that is skipped, not passed, on a platform without DPAPI.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "DPAPI is Windows-only.";
    }
}
