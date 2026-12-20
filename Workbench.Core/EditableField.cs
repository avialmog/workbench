namespace Workbench.Core;

/// <summary>How a field is edited. Each tracker's many types come down to these.</summary>
public enum FieldKind
{
    Text,
    MultiLine,
    Number,

    /// <summary>Written as 2026-12-31 in both trackers.</summary>
    Date,

    /// <summary>One of <see cref="EditableField.Options"/>, held as its id.</summary>
    Choice,

    /// <summary>Any of them, held as their ids with a line break between.</summary>
    MultiChoice,

    /// <summary>A name or an e-mail address, or nothing for nobody.</summary>
    Person,

    /// <summary>Words, with a space between.</summary>
    Tags,

    /// <summary>A value the server will not show, so an empty box means "as it is".</summary>
    Secret,

    /// <summary>Shown, because it is worth reading, but this program has no safe way to write it.</summary>
    ReadOnly,
}

public sealed record FieldOption(string Id, string Name);

/// <summary>
/// One box on a form: a field of a work item, or a parameter of a pipeline. Every value is text
/// here; the client that made the field knows what to turn it back into.
/// </summary>
public sealed record EditableField(string Id, string Name, FieldKind Kind, string Value = "")
{
    public IReadOnlyList<FieldOption> Options { get; init; } = [];
    public bool Required { get; init; }

    /// <summary>The parts of a rich text that <see cref="Value"/> only stands in for.</summary>
    internal IReadOnlyList<RichText.Part> Kept { get; init; } = [];

    public bool HasKeptParts => Kept.Count > 0;

    /// <summary>What the client that made this field has to turn the text back into.</summary>
    internal string Type { get; init; } = "";
}

/// <param name="Version">
/// What identifies this state of the item to its tracker, so that a save can tell whether anyone
/// has changed it since.
/// </param>
public sealed record WorkItemForm(WorkItem Item, IReadOnlyList<EditableField> Fields, string Version)
{
    /// <summary>What a form for a new item is about, until there is one.</summary>
    internal static WorkItem Blank(string type) =>
        new() { Id = 0, Key = "", Type = type, Title = "", State = "", IsOpen = true };
}
