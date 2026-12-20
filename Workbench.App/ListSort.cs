using System;
using System.Collections.Generic;
using System.Linq;

namespace Workbench.App;

/// <summary>
/// Which column a list is sorted by, and which way.
///
/// Replaced rather than changed on each click, so that raising the one property that holds it
/// makes every heading re-read its arrow through the indexer.
/// </summary>
public sealed record ListSort(string Column, bool Descending)
{
    /// <summary>
    /// No column: the rows stay as the server gave them. For a query the person wrote, whose own
    /// ORDER BY would otherwise be undone here.
    /// </summary>
    public static readonly ListSort AsGiven = new("", false);

    /// <summary>The arrow beside a heading, or nothing when the list is sorted by another.</summary>
    public string this[string column] => column != Column ? "" : Descending ? "▼" : "▲";

    /// <summary>
    /// A second click on the same heading turns it round. A new one starts from A, except where
    /// the newest or the longest is what people look for first.
    /// </summary>
    public ListSort Click(string column, bool startsDescending) =>
        column == Column ? this with { Descending = !Descending } : new(column, startsDescending);

    /// <summary>
    /// Rows with nothing in the column go last whichever way it is sorted - a screen of blanks is
    /// never what was asked for - and ties keep the order the server gave.
    /// </summary>
    public IEnumerable<T> Apply<T>(IEnumerable<T> rows, Func<T, object?> key)
    {
        if (Column.Length == 0) return rows;

        var keyed = rows.Select(row => (Row: row, Key: key(row))).ToArray();
        var filled = keyed.Where(pair => !IsBlank(pair.Key));

        var sorted = Descending
            ? filled.OrderByDescending(pair => pair.Key, Order)
            : filled.OrderBy(pair => pair.Key, Order);

        return sorted.Concat(keyed.Where(pair => IsBlank(pair.Key))).Select(pair => pair.Row);
    }

    private static bool IsBlank(object? key) => key is null or "";

    private static readonly IComparer<object?> Order = Comparer<object?>.Create((a, b) =>
        a is string x && b is string y
            ? string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase)
            : Comparer<object?>.Default.Compare(a, b));
}
