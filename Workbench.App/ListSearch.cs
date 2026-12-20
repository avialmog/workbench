using System;
using System.Linq;

namespace Workbench.App;

/// <summary>
/// The search box above a list. It narrows the rows already loaded, as the person types, and asks
/// the server nothing - unlike the filters in the sidebar, which change the query.
/// </summary>
internal static class ListSearch
{
    /// <summary>
    /// Every word has to appear somewhere in the row, in any order and any column, so
    /// "dana active" finds the active items that are Dana's.
    /// </summary>
    public static bool Matches(string? search, params string[] columns) =>
        (search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .All(word => columns.Any(column => column.Contains(word, StringComparison.CurrentCultureIgnoreCase)));
}
