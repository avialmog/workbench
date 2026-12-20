using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Workbench.App;

/// <summary>What the two lists have in common now that their rows can be opened.</summary>
internal static class Rows
{
    /// <summary>
    /// Makes <paramref name="shown"/> match <paramref name="wanted"/> by moving as little as
    /// possible. Emptying and refilling it would be simpler, and would also drop the selection,
    /// the scroll position and the cursor in any open row, once a minute, on a timer.
    /// </summary>
    public static void Sync<T>(ObservableCollection<T> shown, IReadOnlyList<T> wanted) where T : class
    {
        var keep = wanted.ToHashSet<T>(ReferenceEqualityComparer.Instance);
        for (var i = shown.Count - 1; i >= 0; i--)
            if (!keep.Contains(shown[i])) shown.RemoveAt(i);

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < shown.Count && ReferenceEquals(shown[i], wanted[i])) continue;

            var at = -1;
            for (var j = i + 1; j < shown.Count && at < 0; j++)
                if (ReferenceEquals(shown[j], wanted[i])) at = j;

            if (at < 0) shown.Insert(i, wanted[i]);
            else shown.Move(at, i);
        }
    }

    /// <summary>
    /// The row an event belongs to, or null when it came from inside an opened one: a double click
    /// there selects a word. The row's own buttons are left out too, having done their own work on
    /// the first click.
    /// </summary>
    public static object? RowOf(object? source)
    {
        if (source is not Visual visual) return null;
        if (visual.GetSelfAndVisualAncestors().Any(v => v is Button || v is Control control && control.Classes.Contains("opened")))
            return null;

        return visual.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext;
    }

    /// <summary>
    /// Keeps the keys that move around a list from leaving a box that had no use for them: Down in
    /// a one-line box would otherwise move the selection, and the focus with it.
    /// </summary>
    public static void KeepKeys(KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End
            or Key.PageUp or Key.PageDown or Key.Enter or Key.Space or Key.A)
            e.Handled = true;
    }
}
