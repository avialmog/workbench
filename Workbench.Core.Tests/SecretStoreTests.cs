namespace Workbench.Core.Tests;

/// <summary>
/// These run only on Windows, because DPAPI is Windows. On anything else they are skipped rather
/// than passed, so a green run elsewhere does not claim to have checked the token store.
/// </summary>
public class SecretStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(
        Path.GetTempPath(), "workbench-tests-" + Guid.NewGuid().ToString("n")[..8]);
    private readonly string? previous;

    public SecretStoreTests()
    {
        previous = SecretStore.Directory;
        SecretStore.Directory = directory;
    }

    public void Dispose()
    {
        SecretStore.Directory = previous!;
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void TheSettingsHalfIsPlainJsonAndTheTokenIsNotInIt()
    {
        SecretStore.SaveConnection(new Connection("contoso", "Fabrikam"));
        if (OperatingSystem.IsWindows()) SecretStore.SaveToken("pat-aaaabbbbccccdddd");

        var settings = File.ReadAllText(Path.Combine(directory, "connection.json"));

        Assert.Contains("contoso", settings, StringComparison.Ordinal);
        // The point of keeping the two apart: this file can be read, edited and pasted into a bug
        // report without exposing anything.
        Assert.DoesNotContain("pat-", settings, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsSurviveARoundTrip()
    {
        var connection = new Connection("contoso", "Big Project", "https://tfs.local/tfs");
        SecretStore.SaveConnection(connection);

        Assert.Equal(connection, SecretStore.LoadConnection());
    }

    [Fact]
    public void AHandEditedSettingsFileThatNoLongerParsesDoesNotStopTheProgramStarting()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "connection.json"), "{ not json");

        Assert.Null(SecretStore.LoadConnection());
    }

    [Fact]
    public void NoSettingsFileIsNotAnError()
    {
        Assert.Null(SecretStore.LoadConnection());
    }

    [WindowsFact]
    public void TheTokenComesBackOutOfDpapiUnchanged()
    {
        SecretStore.SaveToken("  pat-aaaabbbbccccdddd  ");

        Assert.True(SecretStore.HasToken);
        // Trimmed: a token pasted out of the Azure DevOps dialog often carries whitespace, and a
        // trailing newline in a Basic header is a 401 with no explanation.
        Assert.Equal("pat-aaaabbbbccccdddd", SecretStore.ReadToken());
    }

    [WindowsFact]
    public void WhatIsOnDiskIsNotTheToken()
    {
        SecretStore.SaveToken("pat-aaaabbbbccccdddd");

        var bytes = File.ReadAllBytes(Path.Combine(directory, "token.secret"));

        Assert.DoesNotContain("pat-aaaabbbbccccdddd",
            System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.True(bytes.Length > 20);
    }

    [WindowsFact]
    public void TheDescriptionIsEnoughToTellTwoTokensApartAndNotEnoughToUseEither()
    {
        SecretStore.SaveToken("pat-aaaabbbbccccdddd");

        var described = SecretStore.Describe();

        Assert.Equal("20 characters, ending …dddd", described);
        Assert.DoesNotContain("pat-aaaabbbb", described, StringComparison.Ordinal);
    }

    [WindowsFact]
    public void ForgettingTheTokenRemovesTheFile()
    {
        SecretStore.SaveToken("pat-aaaabbbbccccdddd");
        SecretStore.ForgetToken();

        Assert.False(SecretStore.HasToken);
        Assert.Equal("none stored", SecretStore.Describe());
        Assert.Throws<InvalidOperationException>(() => SecretStore.ReadToken());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankTokenIsRefusedBeforeItReachesDisk(string token)
    {
        Assert.Throws<ArgumentException>(() => SecretStore.SaveToken(token));
        Assert.False(SecretStore.HasToken);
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
