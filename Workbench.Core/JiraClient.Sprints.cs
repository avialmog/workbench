using System.Text.Json;

namespace Workbench.Core;

/// <summary>The sprints the filter offers.</summary>
public sealed partial class JiraClient
{
    /// <summary>How many finished sprints are offered. A project a few years old has hundreds.</summary>
    internal const int FinishedSprintsOffered = 20;

    /// <summary>
    /// The sprints of every scrum board that shows the project. Sprints belong to boards, not to
    /// projects, so this is the only way to them; a kanban board has none and is not asked.
    /// </summary>
    public async Task<IReadOnlyList<Core.Sprint>> ListSprintsAsync(CancellationToken ct = default)
    {
        var boards = new List<long>();
        await PageAsync($"board?projectKeyOrId={Uri.EscapeDataString(Connection.ProjectKey)}&type=scrum",
            board => { if (board.TryGetProperty("id", out var id) && id.TryGetInt64(out var n)) boards.Add(n); }, ct);

        var found = new List<Core.Sprint>();
        foreach (var board in boards)
        {
            try
            {
                await PageAsync($"board/{board}/sprint?state=active,future,closed",
                    sprint => { if (ReadSprint(sprint) is { } s) found.Add(s); }, ct);
            }
            catch (TrackerException)
            {
                // A board whose filter this account cannot see answers with an error; the others
                // still have sprints worth offering.
            }
        }

        var now = DateTimeOffset.UtcNow;
        var finished = found.Where(s => !s.IsCurrent && s.Start is { } start && start <= now)
            .OrderByDescending(s => s.Start).Skip(FinishedSprintsOffered).Select(s => s.Id).ToHashSet();
        return Core.Sprint.InOrder(found.Where(s => !finished.Contains(s.Id)), now);
    }

    /// <summary>
    /// Current means active, as on the board. Active is a state someone ends by hand, so on a
    /// board where nobody does, sprints months old are still active - and still hold the work,
    /// which is why their dates are not used to second-guess it.
    /// </summary>
    internal static Core.Sprint? ReadSprint(JsonElement sprint)
    {
        if (!sprint.TryGetProperty("id", out var id) || !id.TryGetInt64(out var number)) return null;
        return new Core.Sprint(number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Text(sprint, "name"), Date(sprint, "startDate"), Date(sprint, "endDate"),
            Text(sprint, "state") == "active");
    }

    /// <summary>
    /// The agile API pages with <c>isLast</c> rather than a total. Stopped at ten pages all the
    /// same, so a server that never says it is done cannot keep this going.
    /// </summary>
    private async Task PageAsync(string path, Action<JsonElement> each, CancellationToken ct)
    {
        const int size = 50;
        for (var page = 0; page < 10; page++)
        {
            var separator = path.Contains('?') ? '&' : '?';
            using var json = await SendAsync(HttpMethod.Get,
                new Uri(await RootAsync(ct), $"../../agile/1.0/{path}{separator}startAt={page * size}&maxResults={size}"),
                null, ct);

            if (!json.RootElement.TryGetProperty("values", out var values) ||
                values.ValueKind != JsonValueKind.Array || values.GetArrayLength() == 0)
                return;

            foreach (var value in values.EnumerateArray()) each(value);

            if (!json.RootElement.TryGetProperty("isLast", out var last) || last.ValueKind != JsonValueKind.False)
                return;
        }
    }
}
