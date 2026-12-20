using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Workbench.Core;

/// <summary>
/// What one invocation of git produced: its exit code and the two streams, kept apart.
///
/// They are kept apart because git uses them differently from most programs. Progress and
/// warnings go to stderr on success - "Everything up-to-date", the counting lines of a fetch -
/// so a non-empty stderr is not a failure, and a failure is not always on stderr. Only the exit
/// code says which happened, and <see cref="Message"/> is for showing a person what git said.
/// </summary>
public sealed record GitResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;

    /// <summary>
    /// Git's own words, preferring stderr, which is where it explains itself. Never this
    /// program's paraphrase: "fatal: refusing to merge unrelated histories" tells a person what
    /// to do next, and "could not pull" does not.
    /// </summary>
    public string Message =>
        !string.IsNullOrWhiteSpace(Error) ? Error.Trim()
        : !string.IsNullOrWhiteSpace(Output) ? Output.Trim()
        : $"git exited with code {ExitCode}.";
}

/// <summary>A git command that failed, carrying git's own explanation.</summary>
public sealed class GitException(string message, int exitCode = -1) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>
/// Runs git. An interface so the tests can drive every parser and every decision in this
/// assembly from recorded output, with no repository on disk and nothing to clean up.
/// </summary>
public interface IGitRunner
{
    Task<GitResult> RunAsync(
        string workingDirectory, IReadOnlyList<string> arguments, CancellationToken ct = default);
}

/// <summary>
/// Runs the real git executable, which is the point of the whole tab: the repository is read and
/// written by the same program the person uses from their shell, with their config, their
/// credential helper, their hooks. Nothing here reimplements git.
/// </summary>
public sealed class GitProcessRunner(string executable = "git", int timeoutSeconds = 120) : IGitRunner
{
    public async Task<GitResult> RunAsync(
        string workingDirectory, IReadOnlyList<string> arguments, CancellationToken ct = default)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // Git writes paths as UTF-8 bytes and this program asks for -z, so nothing is
            // quoted or re-encoded on the way out. Leaving this to the console's code page is
            // how a file with a Hebrew name comes back as question marks.
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };

        // Every argument goes in as its own element. The alternative - one string that Windows
        // splits again - means a branch or a path containing a space, a quote or an ampersand is
        // re-parsed into something else, and a commit message is the most attacker-shaped string
        // in this program because it is typed by hand.
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        // Without this, a repository whose credentials are not cached makes git sit waiting for
        // a username on a terminal that does not exist, and the window hangs with no error. With
        // it, git fails immediately and says so. A credential helper with a GUI - which is what
        // Windows installs by default - still gets to show its dialog; this only stops the
        // text prompt that nothing can answer.
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";

        // Reading the repository should not fight the person's editor for the index lock. Git
        // still takes the lock for operations that genuinely need it, so this does not weaken
        // add or commit; it stops status from taking one just to refresh.
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";

        using var process = new Process { StartInfo = start };

        try
        {
            process.Start();
        }
        catch (Win32Exception error)
        {
            // Overwhelmingly: git is not installed, or not on PATH. Said as that, because the
            // underlying message is "The system cannot find the file specified".
            throw new GitException(
                $"Could not run “{executable}”. Is Git installed and on PATH? ({error.Message})");
        }

        // Closed at once: git must never be able to block on input from a window that has no way
        // to type into it.
        process.StandardInput.Close();

        // Both streams are read while the process runs. Waiting for exit first deadlocks the
        // moment git produces more output than a pipe buffer holds, which a log of any size does.
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var diagnostics = process.StandardError.ReadToEndAsync(ct);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            await process.WaitForExitAsync(deadline.Token);
            return new GitResult(process.ExitCode, await output, await diagnostics);
        }
        catch (OperationCanceledException)
        {
            Kill(process);

            // A cancellation the caller asked for is not an error to report; a timeout is.
            ct.ThrowIfCancellationRequested();
            throw new GitException(
                $"git {string.Join(' ', arguments)} did not finish within {timeoutSeconds} seconds.");
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            // The whole tree: a fetch starts git-remote-https, and killing only the parent
            // leaves that one holding the network connection and the lock.
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // It exited between the check and the kill, which is the outcome we wanted anyway.
        }
    }
}
