using System.Text.Json;
using System.Text.RegularExpressions;

namespace Workbench.Core;

/// <summary>
/// Jira's rich text as something that can be edited in a plain box without losing anything.
///
/// A description is a tree of nodes. Plain paragraphs become plain text; everything else - an
/// image, a mention, a list, a bold word - becomes a numbered marker, such as ⟦2: @Dana⟧, and the
/// node itself is kept aside. Writing puts each node back where its marker is. So text can be
/// added around a screenshot without the screenshot being any the worse for it, and deleting a
/// marker is how the thing it stands for is deleted.
/// </summary>
internal static partial class RichText
{
    internal sealed record Part(JsonElement Node, bool IsBlock);

    [GeneratedRegex(@"⟦(\d+):[^⟧]*⟧")]
    private static partial Regex Marker();

    public static (string Text, IReadOnlyList<Part> Kept) Read(JsonElement document)
    {
        var kept = new List<Part>();
        if (document.ValueKind != JsonValueKind.Object) return ("", kept);

        string Keep(JsonElement node, bool isBlock)
        {
            // Cloned because it outlives the response it was read from.
            kept.Add(new Part(node.Clone(), isBlock));
            return $"⟦{kept.Count}: {Describe(node)}⟧";
        }

        string Inline(JsonElement node) => Type(node) switch
        {
            "hardBreak" => "\n",
            "text" when !node.TryGetProperty("marks", out _) && !TextOf(node).Contains('⟦') => TextOf(node),
            _ => Keep(node, isBlock: false),
        };

        var blocks = Children(document).Select(block =>
            Type(block) == "paragraph" && !block.TryGetProperty("marks", out _)
                ? string.Concat(Children(block).Select(Inline))
                : Keep(block, isBlock: true)).ToArray();

        return (string.Join("\n\n", blocks), kept);
    }

    /// <summary>The document, or null when there is nothing in it, which is how a field is emptied.</summary>
    public static object? Write(string text, IReadOnlyList<Part> kept)
    {
        var blocks = new List<object>();
        var line = new List<object>();
        var lineBreak = new { type = "hardBreak" };

        void EndParagraph()
        {
            while (line.Count > 0 && ReferenceEquals(line[^1], lineBreak)) line.RemoveAt(line.Count - 1);
            if (line.Count > 0) blocks.Add(new { type = "paragraph", content = line.ToArray() });
            line.Clear();
        }

        void AddText(string words)
        {
            var parts = words.Split('\n');
            for (var i = 0; i < parts.Length; i++)
            {
                if (i > 0 && line.Count > 0) line.Add(lineBreak);
                // Jira refuses a text node with nothing in it.
                if (parts[i].Length > 0) line.Add(new { type = "text", text = parts[i] });
            }
        }

        foreach (var paragraph in Regex.Split(text.ReplaceLineEndings("\n"), "\n{2,}"))
        {
            var at = 0;
            foreach (Match marker in Marker().Matches(paragraph))
            {
                // A number nothing was kept under was typed by hand, and is just text.
                if (!int.TryParse(marker.Groups[1].Value, out var number) || number < 1 || number > kept.Count)
                    continue;

                AddText(paragraph[at..marker.Index]);
                at = marker.Index + marker.Length;

                var part = kept[number - 1];
                if (part.IsBlock)
                {
                    EndParagraph();
                    blocks.Add(part.Node);
                }
                else
                {
                    line.Add(part.Node);
                }
            }

            AddText(paragraph[at..]);
            EndParagraph();
        }

        return blocks.Count == 0 ? null : new { type = "doc", version = 1, content = blocks.ToArray() };
    }

    private static string Describe(JsonElement node)
    {
        var words = Type(node) == "mention" && node.TryGetProperty("attrs", out var who) &&
                    who.TryGetProperty("text", out var name)
            ? name.GetString() ?? ""
            : AllText(node);

        words = words.Replace('⟦', '[').Replace('⟧', ']').ReplaceLineEndings(" ").Trim();
        if (words.Length > 40) words = words[..40] + "…";

        var kind = Type(node) switch
        {
            "mention" or "text" => "",
            "mediaSingle" or "mediaGroup" or "mediaInline" or "media" => "image or file",
            "bulletList" or "orderedList" or "taskList" => "list",
            "codeBlock" => "code",
            "inlineCard" or "blockCard" or "embedCard" => "link",
            "rule" => "line",
            var other => other,
        };

        return kind.Length == 0 ? words : words.Length == 0 ? kind : $"{kind} {words}";
    }

    private static string AllText(JsonElement node) => Type(node) == "text"
        ? TextOf(node)
        : string.Join(" ", Children(node).Select(AllText).Where(t => t.Length > 0));

    private static string Type(JsonElement node) =>
        node.TryGetProperty("type", out var type) ? type.GetString() ?? "" : "";

    private static string TextOf(JsonElement node) =>
        node.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "";

    private static IEnumerable<JsonElement> Children(JsonElement node) =>
        node.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array
            ? content.EnumerateArray()
            : [];
}
