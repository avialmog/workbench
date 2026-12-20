using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Workbench.Core;

namespace Workbench.App.ViewModels;

/// <summary>One option of a field that takes several.</summary>
public sealed partial class OptionCheck(FieldOption option, bool isChecked) : ObservableObject
{
    public FieldOption Option { get; } = option;
    [ObservableProperty] public partial bool IsChecked { get; set; } = isChecked;
}

/// <summary>One box on a form, with what has been typed in it.</summary>
public sealed partial class FieldEdit : ObservableObject
{
    private readonly string original;
    private FieldOption? choice;

    public FieldEdit(EditableField field, IReadOnlyList<string>? people = null)
    {
        Field = field;
        Value = field.Value;
        if (IsPerson) People = people ?? [];

        if (IsChoice)
        {
            var options = field.Options.ToList();
            // A value the list does not have - an option since retired - is still the value, and
            // a box that could not show it would look empty and save as empty.
            if (field.Value.Length > 0 && options.All(o => o.Id != field.Value))
                options.Insert(0, new FieldOption(field.Value, field.Value));
            if (options.All(o => o.Id.Length > 0) && (!field.Required || field.Value.Length == 0))
                options.Insert(0, new FieldOption("", Localization.Strings["fieldNone"]));

            Options = options;
            choice = options.First(o => o.Id == field.Value);
        }

        if (IsMultiChoice)
        {
            var chosen = field.Value.Split('\n');
            Checks = [.. field.Options.Select(o => new OptionCheck(o, chosen.Contains(o.Id)))];
            foreach (var check in Checks) check.PropertyChanged += (_, _) => Touched();
        }

        original = Current;
    }

    public EditableField Field { get; }
    public string Name => Field.Name;
    public IReadOnlyList<FieldOption> Options { get; } = [];
    public IReadOnlyList<OptionCheck> Checks { get; } = [];

    /// <summary>
    /// Names to pick from. Suggestions rather than the only answers: someone who can be assigned
    /// work can still be missing from the list, so a name can be typed as well.
    /// </summary>
    public IReadOnlyList<string> People { get; } = [];

    public bool IsChoice => Field.Kind == FieldKind.Choice;
    public bool IsMultiChoice => Field.Kind == FieldKind.MultiChoice;
    public bool IsMultiLine => Field.Kind == FieldKind.MultiLine;
    public bool IsPerson => Field.Kind == FieldKind.Person;
    public bool IsSecret => Field.Kind == FieldKind.Secret;
    public bool IsLine => !IsChoice && !IsMultiChoice && !IsMultiLine && !IsSecret && !IsPerson;

    public string Hint => Field.Kind switch
    {
        FieldKind.Person => Localization.Strings["fieldPersonHint"],
        FieldKind.Date => "2026-12-31",
        FieldKind.Tags => Localization.Strings["fieldTagsHint"],
        _ => "",
    };

    [ObservableProperty] public partial string? Value { get; set; }

    partial void OnValueChanged(string? value) => Touched();

    /// <summary>
    /// Never set to nothing. A ComboBox clears its selection, and writes that back here, whenever
    /// its list is replaced - which happens as rows scroll in and out of view. "None" is an option
    /// of its own, so a null is always that and never a choice.
    /// </summary>
    public FieldOption? Choice
    {
        get => choice;
        set
        {
            if (value is null || value == choice) return;
            choice = value;
            OnPropertyChanged();
            Touched();
        }
    }

    public string Current => Field.Kind switch
    {
        FieldKind.Choice => choice?.Id ?? "",
        FieldKind.MultiChoice => string.Join("\n", Checks.Where(c => c.IsChecked).Select(c => c.Option.Id)),
        FieldKind.MultiLine => (Value ?? "").ReplaceLineEndings("\n").TrimEnd(),
        _ => (Value ?? "").Trim(),
    };

    public bool IsChanged => Field.Kind != FieldKind.ReadOnly && Current != original;

    private void Touched()
    {
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(IsChanged));
    }

    /// <summary>What is wrong with it, in words, or null.</summary>
    public string? Problem()
    {
        var text = Localization.Strings;
        if (Current.Length == 0)
            return Field.Required && Field.Options.All(o => o.Id.Length > 0)
                ? text.Format("fieldRequired", Name)
                : null;

        return Field.Kind switch
        {
            FieldKind.Number when !double.TryParse(Current, NumberStyles.Float, CultureInfo.InvariantCulture, out _) =>
                text.Format("fieldNotNumber", Name),
            FieldKind.Date when !DateTime.TryParseExact(
                    Current, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) =>
                text.Format("fieldNotDate", Name),
            _ => null,
        };
    }
}

/// <summary>A form: its fields, laid out by how much room each needs.</summary>
public sealed class FieldSet : ObservableObject
{
    private readonly FieldEdit[] all;

    public FieldSet(IEnumerable<EditableField> fields, IReadOnlyList<string>? people = null)
    {
        all = [.. fields.Select(f => new FieldEdit(f, people))];

        Title = [.. all.Where(IsTitle)];
        Short = [.. all.Where(f => !IsTitle(f) && (f.IsChoice || f.IsSecret || f.IsPerson || f.IsLine && !IsFixed(f)))];
        Long = [.. all.Where(f => f.IsMultiLine || f.IsMultiChoice)];
        Fixed = [.. all.Where(f => IsFixed(f) && f.Field.Value.Length > 0)];
        HasKeptParts = all.Any(f => f.Field.HasKeptParts);

        foreach (var field in all) field.PropertyChanged += OnFieldChanged;
    }

    private static bool IsTitle(FieldEdit field) => field.Field.Id is "summary" or "System.Title";
    private static bool IsFixed(FieldEdit field) => field.Field.Kind == FieldKind.ReadOnly;

    public IReadOnlyList<FieldEdit> Title { get; }
    public IReadOnlyList<FieldEdit> Short { get; }
    public IReadOnlyList<FieldEdit> Long { get; }

    /// <summary>The ones that can only be read here, and have something to read.</summary>
    public IReadOnlyList<FieldEdit> Fixed { get; }

    public bool HasKeptParts { get; }
    public bool IsDirty => all.Any(f => f.IsChanged);

    public IReadOnlyDictionary<string, string> Changes() =>
        all.Where(f => f.IsChanged).ToDictionary(f => f.Field.Id, f => f.Current);

    /// <summary>
    /// The first thing wrong. For an item only what was changed is looked at: one that was already
    /// missing something can still have its title corrected.
    /// </summary>
    public string? Problem(bool changedOnly) =>
        all.Where(f => f.IsChanged || !changedOnly).Select(f => f.Problem()).FirstOrDefault(p => p is not null);

    /// <summary>Carries over what was typed in another form, for the boxes both of them have.</summary>
    internal void TakeTyped(FieldSet other)
    {
        foreach (var from in other.all.Where(f => f.IsChanged && !f.IsChoice && !f.IsMultiChoice))
            if (all.FirstOrDefault(f => f.Field.Id == from.Field.Id && f.Field.Kind == from.Field.Kind) is { } to)
                to.Value = from.Value;
    }

    internal FieldEdit this[string id] => all.Single(f => f.Field.Id == id);

    private void OnFieldChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FieldEdit.IsChanged)) OnPropertyChanged(nameof(IsDirty));
    }
}
