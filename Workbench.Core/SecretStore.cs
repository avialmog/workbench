using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Workbench.Core;

/// <summary>
/// Keeps the personal access token on disk in a form only this Windows account can read.
///
/// DPAPI with <see cref="DataProtectionScope.CurrentUser"/> means the ciphertext is bound to the
/// logged-in user: copying the file to another machine, or reading it as another account on this
/// one, yields nothing. That is weaker than a hardware-backed store and stronger than a token in
/// a config file, which is what this replaces.
///
/// The token is never written anywhere else - not to a log, not into the settings file, not into
/// an exception message. <see cref="Describe"/> exists so the user interface can prove a token is
/// present without ever displaying it.
/// </summary>
public static class SecretStore
{
    /// <summary>
    /// A fixed, non-secret salt. DPAPI's optional entropy is not a password - it only ensures
    /// that another program running as the same user cannot decrypt this blob by accident, and
    /// there is no point hiding it.
    /// </summary>
    private static readonly byte[] Entropy = "Workbench/azure-devops/pat/v1"u8.ToArray();

    public static string Directory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Workbench");

    private static string SecretPath => Path.Combine(Directory, "token.secret");
    private static string SettingsPath => Path.Combine(Directory, "connection.json");

    public static bool HasToken => File.Exists(SecretPath);

    /// <summary>
    /// What the interface may say about the stored token: its length and its last four
    /// characters. Azure DevOps tokens are opaque, but the tail is enough for a person to tell
    /// which of their tokens is loaded, and far too little to use.
    /// </summary>
    public static string Describe()
    {
        if (!HasToken) return "none stored";
        var token = ReadToken();
        return token.Length <= 4
            ? $"{token.Length} characters"
            : $"{token.Length} characters, ending …{token[^4..]}";
    }

    public static void SaveToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new ArgumentException("A personal access token cannot be blank.", nameof(token));

        System.IO.Directory.CreateDirectory(Directory);
        var plain = Encoding.UTF8.GetBytes(token.Trim());
        File.WriteAllBytes(SecretPath, Protect(plain));
        Array.Clear(plain);
    }

    public static string ReadToken()
    {
        if (!HasToken)
            throw new InvalidOperationException(
                "No personal access token is stored yet. Add one in Settings.");

        return Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(SecretPath)));
    }

    public static void ForgetToken()
    {
        if (File.Exists(SecretPath)) File.Delete(SecretPath);
    }

    public static Connection? LoadConnection()
    {
        if (!File.Exists(SettingsPath)) return null;
        try
        {
            return JsonSerializer.Deserialize<Connection>(File.ReadAllText(SettingsPath));
        }
        catch (JsonException)
        {
            // A hand-edited settings file that no longer parses should not stop the application
            // from starting; the settings page will simply come up blank.
            return null;
        }
    }

    public static void SaveConnection(Connection connection)
    {
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(SettingsPath,
            JsonSerializer.Serialize(connection, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static byte[] Protect(byte[] plain) => OperatingSystem.IsWindows()
        ? ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser)
        : throw new PlatformNotSupportedException(
            "Token storage uses Windows DPAPI. On another platform, read the token from the " +
            "WORKBENCH_TOKEN environment variable instead.");

    private static byte[] Unprotect(byte[] cipher) => OperatingSystem.IsWindows()
        ? ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser)
        : throw new PlatformNotSupportedException("Token storage uses Windows DPAPI.");
}
