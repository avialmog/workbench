using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Workbench.Core;

/// <summary>What has to be known to start a pipeline: its branch, and what it lets be set.</summary>
/// <param name="Branch">As it is written, "main" rather than "refs/heads/main".</param>
/// <param name="Parameters">
/// Both of the things a person would call a parameter: the parameters a YAML file declares, and
/// the variables marked as settable when queueing, which is all a classic pipeline has.
/// </param>
/// <param name="Problem">Why the YAML file's own parameters could not be read, if they could not.</param>
public sealed record PipelineLaunch(
    int DefinitionId, string Name, string Branch, bool IsYaml,
    IReadOnlyList<EditableField> Parameters, string? Problem = null);

/// <summary>One line of what a run did: a stage, a job or a step.</summary>
/// <param name="Depth">How far in it belongs, from 0.</param>
/// <param name="Issues">The errors and warnings it reported.</param>
public sealed record RunStep(
    string Name, int Depth, RunOutcome Outcome, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt,
    IReadOnlyList<string> Issues);

/// <param name="Values">The variables and parameters it was started with, as "name = value".</param>
public sealed record PipelineRunDetail(
    PipelineRun Run, string Commit, string Message, string Queue,
    IReadOnlyList<string> Values, IReadOnlyList<RunStep> Steps);

/// <summary>Reads the parameters a pipeline's YAML file declares at its top.</summary>
internal static class PipelineYaml
{
    public const string TemplateParameter = "template";
    public const string Variable = "variable";

    public static IReadOnlyList<EditableField> ReadParameters(string yaml)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(yaml));
        }
        catch (YamlException error)
        {
            throw new TrackerException($"The pipeline's YAML file could not be read: {error.Message}");
        }

        if (stream.Documents.Count == 0 ||
            stream.Documents[0].RootNode is not YamlMappingNode root ||
            Child(root, "parameters") is not YamlSequenceNode declared)
            return [];

        return [.. declared.OfType<YamlMappingNode>().Select(Read).OfType<EditableField>()];
    }

    private static EditableField? Read(YamlMappingNode node)
    {
        var name = Scalar(node, "name");
        if (name.Length == 0) return null;

        var initial = Child(node, "default");
        var value = initial switch
        {
            null => "",
            YamlScalarNode scalar => scalar.Value ?? "",
            _ => Text(initial),
        };

        var field = new EditableField(
            name, Scalar(node, "displayName") is { Length: > 0 } label ? label : name, FieldKind.Text, value)
        {
            Type = TemplateParameter,
            Required = initial is null,
        };

        if (Child(node, "values") is YamlSequenceNode values)
        {
            var options = values.OfType<YamlScalarNode>()
                .Select(v => new FieldOption(v.Value ?? "", v.Value ?? "")).ToArray();
            return field with
            {
                Kind = FieldKind.Choice, Options = options, Required = true,
                // Without a default, Azure DevOps takes the first of the values.
                Value = initial is null ? options.FirstOrDefault()?.Id ?? "" : value,
            };
        }

        return Scalar(node, "type").ToLowerInvariant() switch
        {
            "boolean" => field with
            {
                Kind = FieldKind.Choice, Required = true, Options = [new("true", "true"), new("false", "false")],
                Value = value.ToLowerInvariant() is "true" or "yes" or "on" ? "true" : "false",
            },
            "number" => field with { Kind = FieldKind.Number },
            "" or "string" => field,
            "object" => field with { Kind = FieldKind.MultiLine },
            // Steps, jobs, stages and the like. They are for templates to pass each other, and
            // Azure DevOps does not offer them when running a pipeline either.
            _ => null,
        };
    }

    private static string Text(YamlNode node)
    {
        var writer = new StringWriter();
        new YamlStream(new YamlDocument(node)).Save(writer, assignAnchors: false);
        var text = writer.ToString().ReplaceLineEndings("\n").Trim();
        return text.EndsWith("\n...", StringComparison.Ordinal) ? text[..^4] : text;
    }

    private static YamlNode? Child(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value : null;

    private static string Scalar(YamlMappingNode node, string key) =>
        Child(node, key) is YamlScalarNode { Value: { } value } ? value : "";
}
