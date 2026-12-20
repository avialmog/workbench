namespace Workbench.Core.Tests;

/// <summary>
/// Stands in for the git executable, answering from a script and recording what it was asked.
///
/// The same caveat as <see cref="StubTransport"/> applies, and is worth repeating: the output
/// below is written from git's documented porcelain formats, not captured from a live
/// repository. These tests therefore establish that this program reads the documented shape, and
/// that the arguments it builds are the ones it means to build - which is the half that cannot
/// be checked by running it once and seeing a plausible list.
/// </summary>
public sealed class StubGit : IGitRunner
{
    private readonly Queue<GitResult> answers = new();

    public List<(string Directory, string[] Arguments)> Calls { get; } = [];

    public StubGit Says(string output)
    {
        answers.Enqueue(new GitResult(0, output, ""));
        return this;
    }

    public StubGit Fails(string error, int exitCode = 1)
    {
        answers.Enqueue(new GitResult(exitCode, "", error));
        return this;
    }

    public Task<GitResult> RunAsync(
        string workingDirectory, IReadOnlyList<string> arguments, CancellationToken ct = default)
    {
        Calls.Add((workingDirectory, [.. arguments]));

        return Task.FromResult(answers.Count > 0
            ? answers.Dequeue()
            : new GitResult(0, "", ""));
    }

    public LocalGit Git => new(this);

    public string[] LastArguments => Calls[^1].Arguments;
}
