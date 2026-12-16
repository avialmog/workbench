using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Workbench.Core;

/// <summary>
/// Keeps the credentials on disk in a form only this Windows account can read.
///
/// DPAPI with <see cref="DataProtectionScope.CurrentUser"/> binds the ciphertext to the logged-in
/// user: copying the file to another machine, or reading it as another account on this one,
/// yields nothing. That is weaker than a hardware-backed store and stronger than a token in a
/// config file, which is what it replaces.
///
/// There are two secrets, one per tracker, each in its own file. Neither is ever written anywhere
/// else - not to a log, not into the settings file, not into an exception message.
/// <see cref="Describe"/> exists so the interface can prove a token is present without ever
/// displaying it.
/// </summary>
public static class SecretStore
{
    /// <summary>The Azure DevOps personal access token.</summary>
    public const string AzureToken = "azure-devops";

    /// <summary>The Jira API token. The e-mail that goes with it is not a secret and is in the settings.</summary>
    public const string JiraToken = "jira";

    public static string Directory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Workbench");

    private static string SettingsPath => Path.Combine(Directory, "settings.json");

    /// <summary>
    /// One file per secret, named after it. The name reaches a file path, so it is restricted to
    /// the two constants above rather than trusted - a name arriving from anywhere else could
    /// otherwise walk out of this directory.
    /// </summary>
    private static string PathOf(string name)
    {
        if (name != AzureToken && name != JiraToken)
            throw new ArgumentException($"Unknown secret “{name}”.", nameof(name));

        return Path.Combine(Directory, $"{name}.secret");
    }

    /// <summary>
    /// A fixed, non-secret salt, different per secret. DPAPI's optional entropy is not a password
    /// - it only ensures that another program running as the same user cannot decrypt the blob by
    /// accident, and there is no point hiding it.
    /// </summary>
    private static byte[] EntropyFor(string name) =>
        Encoding.UTF8.GetBytes($"Workbench/{name}/token/v1");

    public static bool Has(string name) => File.Exists(PathOf(name));

    /// <summary>
    /// What the interface may say about a stored token: its length and its last four characters.
    /// Both trackers' tokens are opaque, but the tail is enough for a person to tell which of
    /// their tokens is loaded, and far too little to use.
    /// </summary>
    public static string Describe(string name)
    {
        if (!Has(name)) return "none stored";
        var token = Read(name);
        return token.Length <= 4
            ? $"{token.Length} characters"
            : $"{token.Length} characters, ending …{token[^4..]}";
    }

    public static void Save(string name, string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new ArgumentException("A token cannot be blank.", nameof(token));

        System.IO.Directory.CreateDirectory(Directory);
        var plain = Encoding.UTF8.GetBytes(token.Trim());
        File.WriteAllBytes(PathOf(name), Protect(plain, EntropyFor(name)));
        Array.Clear(plain);
    }

    public static string Read(string name)
    {
        if (!Has(name))
            throw new InvalidOperationException($"No {name} token is stored yet. Add one in Settings.");

        return Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(PathOf(name)), EntropyFor(name)));
    }

    public static void Forget(string name)
    {
        var path = PathOf(name);
        if (File.Exists(path)) File.Delete(path);
    }

    public static Settings LoadSettings()
    {
        if (!File.Exists(SettingsPath)) return new Settings();
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) ?? new Settings();
        }
        catch (JsonException)
        {
            // A hand-edited settings file that no longer parses should not stop the program from
            // starting; the settings page simply comes up blank.
            return new Settings();
        }
    }

    public static void SaveSettings(Settings settings)
    {
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(SettingsPath,
            JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static byte[] Protect(byte[] plain, byte[] entropy) => OperatingSystem.IsWindows()
        ? ProtectedData.Protect(plain, entropy, DataProtectionScope.CurrentUser)
        : throw new PlatformNotSupportedException("Token storage uses Windows DPAPI.");

    private static byte[] Unprotect(byte[] cipher, byte[] entropy) => OperatingSystem.IsWindows()
        ? ProtectedData.Unprotect(cipher, entropy, DataProtectionScope.CurrentUser)
        : throw new PlatformNotSupportedException("Token storage uses Windows DPAPI.");
}
