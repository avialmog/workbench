namespace Workbench.Core.Tests;

/// <summary>
/// The one set of tests here that runs the real git.
///
/// Everything else in this file's neighbours answers from recorded output, which proves this
/// program reads git's documented formats and builds the arguments it means to - and cannot
/// prove that the process is started correctly: the encoding of the streams, the handling of a
/// non-zero exit, the closing of standard input, whether -z output survives the pipe. Those are
/// exactly the things that work on the author's machine and fail on someone else's, so they are
/// checked against git itself.
///
/// Each test builds a repository in a new temporary folder and deletes it afterwards. Nothing
/// here touches any repository a person owns, and no test runs a command that reaches a network.
/// </summary>
public class GitProcessRunnerTests : IDisposable
{
    private readonly string folder = Path.Combine(
        Path.GetTempPath(), "workbench-git-" + Guid.NewGuid().ToString("n"));

    private readonly GitProcessRunner runner = new();

    public GitProcessRunnerTests() => Directory.CreateDirectory(folder);

    public void Dispose()
    {
        try
        {
            // Git marks files under .git read-only, which ordinary recursive deletion refuses.
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);

            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary folder is not worth failing a passing test over.
        }
        catch (UnauthorizedAccessException)
        {
        }

        GC.SuppressFinalize(this);
    }

    private LocalGit Git => new(runner);

    private async Task InitAsync()
    {
        // An explicit branch name, so the test does not depend on this machine's init.defaultBranch,
        // and an identity local to this repository, so it does not depend on a global one being
        // configured - and so it cannot write to the person's global config either.
        await runner.RunAsync(folder, ["init", "-b", "main"]);
        await runner.RunAsync(folder, ["config", "user.name", "Workbench Test"]);
        await runner.RunAsync(folder, ["config", "user.email", "test@example.invalid"]);
    }

    private void Write(string name, string text) =>
        File.WriteAllText(Path.Combine(folder, name), text);

    [Fact]
    public async Task AFileIsUntrackedThenStagedThenCommitted()
    {
        await InitAsync();
        Write("README.md", "hello\n");

        var fresh = await Git.StatusAsync(folder);
        Assert.False(fresh.HasCommits);
        Assert.Equal("main", fresh.Branch);
        Assert.Equal(1, fresh.UntrackedCount);
        Assert.False(fresh.CanCommit);

        await Git.StageAsync(folder, ["README.md"]);

        var staged = await Git.StatusAsync(folder);
        Assert.Equal(1, staged.StagedCount);
        Assert.Equal(0, staged.UntrackedCount);
        Assert.True(staged.CanCommit);

        await Git.CommitAsync(folder, "Add a readme");

        var after = await Git.StatusAsync(folder);
        Assert.True(after.IsClean);
        Assert.True(after.HasCommits);

        var commit = Assert.Single(await Git.LogAsync(folder, 10));
        Assert.Equal("Add a readme", commit.Subject);
        Assert.Equal("Workbench Test", commit.Author);
        Assert.Equal(7, commit.ShortHash.Length);
    }

    [Fact]
    public async Task UnstagingPutsAFileBackWithoutTouchingWhatIsOnDisk()
    {
        await InitAsync();
        Write("notes.md", "first\n");
        await Git.StageAsync(folder, ["notes.md"]);

        await Git.UnstageAsync(folder, ["notes.md"]);

        var status = await Git.StatusAsync(folder);
        Assert.Equal(0, status.StagedCount);
        Assert.Equal(1, status.UntrackedCount);

        // The whole point: unstaging is not discarding. The file is still there, unchanged.
        Assert.Equal("first\n", File.ReadAllText(Path.Combine(folder, "notes.md")));
    }

    [Fact]
    public async Task APathWithASpaceInItSurvivesBeingStagedAndReadBack()
    {
        // The argument list, the -z output and the parser, end to end. A single joined command
        // line turns this one file into two paths that do not exist.
        await InitAsync();
        Write("release notes.md", "ok\n");

        await Git.StageAsync(folder, ["release notes.md"]);

        var change = Assert.Single((await Git.StatusAsync(folder)).Changes);
        Assert.Equal("release notes.md", change.Path);
        Assert.True(change.IsStaged);
    }

    [Fact]
    public async Task ANonAsciiPathMakesItThroughThePipeIntact()
    {
        // Git writes paths as UTF-8 bytes. Read with the console's code page they come back as
        // question marks, and a path of question marks names nothing.
        await InitAsync();
        Write("הערות.md", "ok\n");

        await Git.StageAsync(folder, ["הערות.md"]);

        Assert.Equal("הערות.md", Assert.Single((await Git.StatusAsync(folder)).Changes).Path);
    }

    [Fact]
    public async Task ACommitMessageKeepsItsQuotesAndItsNewlines()
    {
        await InitAsync();
        Write("a.txt", "x\n");
        await Git.StageAsync(folder, ["a.txt"]);

        await Git.CommitAsync(folder, "Fix \"the thing\" & move on\n\nWith a body --force");

        var commit = Assert.Single(await Git.LogAsync(folder, 10));
        Assert.Equal("Fix \"the thing\" & move on", commit.Subject);
    }

    [Fact]
    public async Task ARenameIsReportedAsOneFileAndNotTwo()
    {
        await InitAsync();
        Write("before.md", "the same content, long enough for git to score it as a rename\n");
        await Git.StageAsync(folder, ["before.md"]);
        await Git.CommitAsync(folder, "Add it");

        File.Move(Path.Combine(folder, "before.md"), Path.Combine(folder, "after.md"));
        await Git.StageAsync(folder, ["before.md", "after.md"]);

        var change = Assert.Single((await Git.StatusAsync(folder)).Changes);
        Assert.Equal("after.md", change.Path);
        Assert.Equal("before.md", change.RenamedFrom);
    }

    [Fact]
    public async Task TheRootOfASubdirectoryIsTheRepository()
    {
        await InitAsync();
        var inner = Path.Combine(folder, "src", "deep");
        Directory.CreateDirectory(inner);

        var root = await Git.ResolveRootAsync(inner);

        // Compared through the file system rather than as text: a temporary path on Windows is
        // commonly a short name, and git answers with the long one.
        Assert.Equal(
            new DirectoryInfo(folder).FullName.TrimEnd(Path.DirectorySeparatorChar),
            new DirectoryInfo(root).FullName.TrimEnd(Path.DirectorySeparatorChar),
            ignoreCase: true);
    }

    [Fact]
    public async Task AFolderThatIsNotARepositoryIsRefusedInGitsOwnWords()
    {
        // Deliberately not initialised.
        var error = await Assert.ThrowsAsync<GitException>(() => Git.ResolveRootAsync(folder));

        Assert.Contains("not a git repository", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ABranchIsStartedRenamedAndThenDeleted()
    {
        await InitAsync();
        Write("a.txt", "x\n");
        await Git.StageAsync(folder, ["a.txt"]);
        await Git.CommitAsync(folder, "First");

        await Git.CreateBranchAsync(folder, "feature/login");

        var started = await Git.StatusAsync(folder);
        Assert.Equal("feature/login", started.Branch);

        await Git.RenameBranchAsync(folder, "feature/login", "feature/sign-in");

        var renamed = await Git.StatusAsync(folder);
        Assert.Equal("feature/sign-in", renamed.Branch);

        var listed = await Git.BranchesAsync(folder);
        Assert.Contains(listed, b => b is { Name: "feature/sign-in", IsCurrent: true });
        Assert.DoesNotContain(listed, b => b.Name == "feature/login");

        // Delete needs to be standing somewhere else.
        await Git.SwitchAsync(folder, "main");
        await Git.DeleteBranchAsync(folder, "feature/sign-in");

        Assert.DoesNotContain(await Git.BranchesAsync(folder), b => b.Name == "feature/sign-in");
    }

    [Fact]
    public async Task DeletingABranchWithUnmergedWorkIsRefusedUntilItIsForced()
    {
        // The one irreversible thing this program can do, and the check that stands in front of
        // it. git refuses first and explains; only an explicit force gets past.
        await InitAsync();
        Write("a.txt", "x\n");
        await Git.StageAsync(folder, ["a.txt"]);
        await Git.CommitAsync(folder, "First");

        await Git.CreateBranchAsync(folder, "spike");
        Write("b.txt", "only on the spike\n");
        await Git.StageAsync(folder, ["b.txt"]);
        await Git.CommitAsync(folder, "Work that exists nowhere else");
        await Git.SwitchAsync(folder, "main");

        var refusal = await Assert.ThrowsAsync<GitException>(
            () => Git.DeleteBranchAsync(folder, "spike"));

        // git's own sentence, which names the branch and says what to do instead.
        Assert.Contains("not fully merged", refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(await Git.BranchesAsync(folder), b => b.Name == "spike");

        await Git.DeleteBranchAsync(folder, "spike", force: true);

        Assert.DoesNotContain(await Git.BranchesAsync(folder), b => b.Name == "spike");
    }

    [Fact]
    public async Task ABranchNameGitWillNotAcceptCreatesNothing()
    {
        await InitAsync();
        Write("a.txt", "x\n");
        await Git.StageAsync(folder, ["a.txt"]);
        await Git.CommitAsync(folder, "First");

        await Assert.ThrowsAsync<GitException>(() => Git.CreateBranchAsync(folder, "has a space"));
        await Assert.ThrowsAsync<GitException>(() => Git.CreateBranchAsync(folder, "two..dots"));
        await Assert.ThrowsAsync<GitException>(() => Git.CreateBranchAsync(folder, "-rf"));

        // Still on main, with nothing else created.
        var branches = await Git.BranchesAsync(folder);
        Assert.Equal("main", Assert.Single(branches).Name);
    }

    [Fact]
    public async Task AFailingCommandComesBackAsANonZeroExitAndNotAsAHang()
    {
        // The other half of why standard input is closed: a git that waits for input it will
        // never get does not fail, it stops, and the window stops with it.
        var result = await runner.RunAsync(folder, ["rev-parse", "--verify", "no-such-ref"]);

        Assert.False(result.Ok);
        Assert.NotEqual(0, result.ExitCode);
    }

    [Fact]
    public async Task GitThatIsNotThereIsSaidPlainlyRatherThanThrownAsAWin32Error()
    {
        var missing = new GitProcessRunner("git-that-does-not-exist");

        var error = await Assert.ThrowsAsync<GitException>(
            () => missing.RunAsync(folder, ["status"]));

        Assert.Contains("PATH", error.Message);
    }
}
