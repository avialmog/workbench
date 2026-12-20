using System.Text.Json;

namespace Workbench.Core;

/// <summary>A query the person wrote and named, and the tracker whose language it is in.</summary>
public sealed record SavedQuery(string Name, string Text, WorkItemSourceKind Source)
{
    public bool IsNamed(string name) =>
        string.Equals(Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase);
}

/// <summary>
/// Keeps them in a file of their own beside the settings. Settings are configuration that can be
/// typed in again; these are somebody's work, and saving the one should never risk the other.
/// </summary>
public static class SavedQueryStore
{
    private static string FilePath => Path.Combine(SecretStore.Directory, "queries.json");

    public static IReadOnlyList<SavedQuery> Load()
    {
        if (!File.Exists(FilePath)) return [];
        try
        {
            return JsonSerializer.Deserialize<SavedQuery[]>(File.ReadAllText(FilePath)) ?? [];
        }
        catch (JsonException)
        {
            // Set aside rather than ignored, because the next save would write over it.
            File.Move(FilePath, FilePath + ".unreadable", overwrite: true);
            return [];
        }
    }

    public static void Save(IReadOnlyList<SavedQuery> queries)
    {
        Directory.CreateDirectory(SecretStore.Directory);

        // Written whole and then swapped in, so that being interrupted leaves the old file.
        var next = FilePath + ".new";
        File.WriteAllText(next, JsonSerializer.Serialize(queries, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(next, FilePath, overwrite: true);
    }
}
