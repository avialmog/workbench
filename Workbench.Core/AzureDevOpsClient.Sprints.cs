using System.Globalization;
using System.Text.Json;

namespace Workbench.Core;

/// <summary>The sprints the filter offers.</summary>
public sealed partial class AzureDevOpsClient
{
    /// <summary>
    /// Every iteration in the project, from its iteration tree rather than from one team's
    /// settings: a team chooses which iterations it uses, and an item can be in any of them.
    /// </summary>
    public async Task<IReadOnlyList<Sprint>> ListSprintsAsync(CancellationToken ct = default)
    {
        using var json = await GetAsync(Connection.ProjectRoot,
            "wit/classificationnodes/Iterations", [("$depth", "10")], ct);
        var now = DateTimeOffset.UtcNow;
        return Sprint.InOrder(ReadIterations(json.RootElement, DateOnly.FromDateTime(now.UtcDateTime)), now);
    }

    /// <summary>
    /// The tree below the root, flattened. Parents are kept, since a release that holds sprints
    /// is a fair thing to filter by and the filter takes everything under the path it is given.
    /// </summary>
    internal static IEnumerable<Sprint> ReadIterations(JsonElement root, DateOnly today)
    {
        if (!root.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array)
            yield break;

        foreach (var node in children.EnumerateArray())
        {
            var path = IterationPath(Text(node, "path"));
            if (path.Length > 0)
            {
                var start = node.TryGetProperty("attributes", out var a) ? DateOf(a, "startDate") : null;
                var finish = node.TryGetProperty("attributes", out a) ? DateOf(a, "finishDate") : null;

                // Compared as days: the finish is midnight at the start of the sprint's last day,
                // which as a moment would end every sprint a day early.
                var current = start is { } s && finish is { } f &&
                              DateOnly.FromDateTime(s.UtcDateTime) <= today &&
                              today <= DateOnly.FromDateTime(f.UtcDateTime);

                var name = path.Contains('\\') ? path[(path.IndexOf('\\') + 1)..] : path;
                yield return new Sprint(path, name, start, finish, current);
            }

            foreach (var below in ReadIterations(node, today)) yield return below;
        }
    }

    /// <summary>
    /// The tree names a node <c>\Project\Iteration\Sprint 1</c>; a work item's field holds
    /// <c>Project\Sprint 1</c>. The leading slash and the word for the tree go, and the rest is
    /// what <c>UNDER</c> compares with.
    /// </summary>
    internal static string IterationPath(string nodePath)
    {
        var parts = nodePath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length < 3 ? "" : string.Join('\\', parts.Take(1).Concat(parts.Skip(2)));
    }
}
