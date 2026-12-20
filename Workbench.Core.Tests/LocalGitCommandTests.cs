namespace Workbench.Core.Tests;

/// <summary>
/// The commands this program builds, checked argument by argument.
///
/// This half matters more than it looks. A command that is wrong in a way that still runs - a
/// missing <c>--</c>, a push without the remote it meant, a stage with no paths - does not fail;
/// it does something else, to a real repository, and the first sign of it is in the history
/// afterwards.
/// </summary>
public class LocalGitCommandTests
{
    [Fact]
    public async Task StatusIsAskedForInTheMachineFormatWithNulSeparators()
    {
        var stub = new StubGit().Says("# branch.oid aaa\0# branch.head main\0");

        await stub.Git.StatusAsync("C:/repo");

        Assert.Equal(
            ["status", "--porcelain=v2", "--branch", "--untracked-files=normal", "-z"],
            stub.LastArguments);
        Assert.Equal("C:/repo", stub.Calls[^1].Directory);
    }

    [Fact]
    public async Task StagingPutsEveryPathAfterTheDoubleDash()
    {
        // Without it, a file whose name begins with a dash is read as an option. "git add -f"
        // is a real file name and a real flag.
        var stub = new StubGit().Says("");

        await stub.Git.StageAsync("C:/repo", ["-f", "docs/notes.md"]);

        Assert.Equal(["add", "--", "-f", "docs/notes.md"], stub.LastArguments);
    }

    [Fact]
    public async Task StagingNothingIsRefusedRatherThanStagingEverything()
    {
        // "git add --" with no paths is not an error to git; with a pathspec of nothing it is
        // simply a no-op today and a whole-tree add one refactor from now. Either way, a button
        // that stages files nobody selected is the wrong thing to be one typo away from.
        var stub = new StubGit();

        await Assert.ThrowsAsync<GitException>(() => stub.Git.StageAsync("C:/repo", []));
        Assert.Empty(stub.Calls);
    }

    [Fact]
    public async Task UnstagingUsesResetSoThatItWorksBeforeTheFirstCommit()
    {
        // Not "restore --staged", which is the newer spelling and the one this was written with
        // first: it restores the index from HEAD, so in a repository with no commits it fails
        // with "could not resolve HEAD". reset given a path has no source to resolve.
        var stub = new StubGit().Says("");

        await stub.Git.UnstageAsync("C:/repo", ["README.md"]);

        Assert.Equal(["reset", "-q", "--", "README.md"], stub.LastArguments);
    }

    [Fact]
    public async Task UnstagingNothingIsRefusedToo()
    {
        var stub = new StubGit();

        await Assert.ThrowsAsync<GitException>(() => stub.Git.UnstageAsync("C:/repo", []));
        Assert.Empty(stub.Calls);
    }

    [Fact]
    public async Task ACommitMessageIsOneArgumentHoweverItIsWritten()
    {
        // The message is the one string in this program typed freely by a person. It reaches git
        // as a single argument, so quotes, ampersands, newlines and leading dashes in it are
        // text rather than syntax.
        var message = "Fix \"the thing\" & move on\n\nIt was --force all along";
        var stub = new StubGit().Says("");

        await stub.Git.CommitAsync("C:/repo", message);

        Assert.Equal(["commit", "--cleanup=strip", "-m", message], stub.LastArguments);
    }

    [Fact]
    public async Task ABlankCommitMessageNeverReachesGit()
    {
        var stub = new StubGit();

        await Assert.ThrowsAsync<GitException>(() => stub.Git.CommitAsync("C:/repo", "   "));
        Assert.Empty(stub.Calls);
    }

    [Fact]
    public void PushingABranchThatAlreadyTracksSomethingSaysNothingMore()
    {
        var status = new RepositoryStatus("C:/repo", "main", "aaa", "origin/main", 2, 0, []);

        Assert.Equal(["push"], LocalGit.PushArguments(status));
    }

    [Fact]
    public void PushingABranchWithNoUpstreamNamesWhereItIsGoing()
    {
        // A bare "git push" on an untracked branch depends on push.default, which is a setting
        // this program does not own. Naming the remote and the branch makes the outcome the same
        // on every machine, and -u means the next push needs none of this.
        var status = new RepositoryStatus("C:/repo", "spike/local-git", "aaa", null, 0, 0, []);

        Assert.Equal(
            ["push", "--set-upstream", "origin", "spike/local-git"],
            LocalGit.PushArguments(status));
    }

    [Fact]
    public async Task PullingIsFastForwardOnly()
    {
        // The deliberate limitation. A plain pull on diverged history starts a merge that can
        // stop on a conflict, leaving a person mid-operation in a window with no way out of it.
        var stub = new StubGit().Says("");

        await stub.Git.PullAsync("C:/repo");

        Assert.Equal(["pull", "--ff-only"], stub.LastArguments);
    }

    [Fact]
    public async Task FetchingPrunesBranchesThatAreGoneFromTheRemote()
    {
        var stub = new StubGit().Says("");

        await stub.Git.FetchAsync("C:/repo");

        Assert.Equal(["fetch", "--prune"], stub.LastArguments);
    }

    [Fact]
    public async Task SwitchingBranchesCannotBeTurnedIntoDiscardingAFile()
    {
        // "git checkout name" means restore that path when a file is called that, and the files
        // it restores are not recoverable. switch only ever changes branches, and -- settles
        // what the name is meant to be.
        var stub = new StubGit().Says("");

        await stub.Git.SwitchAsync("C:/repo", "release");

        Assert.Equal(["switch", "--", "release"], stub.LastArguments);
    }

    [Fact]
    public async Task AFailedCommandIsReportedInGitsOwnWords()
    {
        var stub = new StubGit().Fails(
            "fatal: Not possible to fast-forward, aborting.");

        var error = await Assert.ThrowsAsync<GitException>(() => stub.Git.PullAsync("C:/repo"));

        // Not a paraphrase. This sentence tells a person what to do next; "could not pull" does
        // not, and they cannot search for it either.
        Assert.Equal("fatal: Not possible to fast-forward, aborting.", error.Message);
        Assert.Equal(1, error.ExitCode);
    }

    [Fact]
    public async Task ALogOfARepositoryWithNoCommitsIsEmptyRatherThanAnError()
    {
        // git exits non-zero here, and it is not a problem worth putting a red bar on screen
        // for: a repository that has just been created has no history, which is the answer.
        var stub = new StubGit().Fails(
            "fatal: your current branch 'main' does not have any commits yet", 128);

        Assert.Empty(await stub.Git.LogAsync("C:/repo", 20));
    }

    [Fact]
    public async Task AnyOtherLogFailureIsStillAnError()
    {
        var stub = new StubGit().Fails("fatal: not a git repository", 128);

        await Assert.ThrowsAsync<GitException>(() => stub.Git.LogAsync("C:/repo", 20));
    }

    [Fact]
    public async Task TheRootIsAskedOfGitRatherThanGuessedFromADotGitFolder()
    {
        // Looking for a .git directory gets the wrong answer for a worktree, where it is a file,
        // and for a submodule, where it points elsewhere. Git already knows.
        var here = AppContext.BaseDirectory;
        var stub = new StubGit().Says("C:/Users/win/Workbench\n");

        var root = await stub.Git.ResolveRootAsync(here);

        Assert.Equal(["rev-parse", "--show-toplevel"], stub.LastArguments);
        Assert.Equal(Path.GetFullPath("C:/Users/win/Workbench"), root);
    }

    [Fact]
    public async Task AFolderThatIsNotInARepositoryIsRefusedWithGitsExplanation()
    {
        var stub = new StubGit().Fails(
            "fatal: not a git repository (or any of the parent directories): .git", 128);

        var error = await Assert.ThrowsAsync<GitException>(
            () => stub.Git.ResolveRootAsync(AppContext.BaseDirectory));

        Assert.Contains("not a git repository", error.Message);
    }

    [Fact]
    public async Task AFolderThatDoesNotExistIsRefusedWithoutRunningAnything()
    {
        var stub = new StubGit();

        await Assert.ThrowsAsync<GitException>(
            () => stub.Git.ResolveRootAsync(Path.Combine(AppContext.BaseDirectory, "no-such-folder")));

        Assert.Empty(stub.Calls);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public async Task AnEmptyPathIsRefusedWithoutRunningAnything(string path, string _)
    {
        var stub = new StubGit();

        await Assert.ThrowsAsync<GitException>(() => stub.Git.ResolveRootAsync(path));

        Assert.Empty(stub.Calls);
    }

    [Fact]
    public async Task StartingABranchChecksTheNameWithGitBeforeUsingIt()
    {
        // The rules for a ref name are longer than they look. Asking git is the only way to be
        // right about them, and it is also what normalises the name that then gets created.
        var stub = new StubGit().Says("feature/login\n").Says("");

        await stub.Git.CreateBranchAsync("C:/repo", "  feature/login  ");

        Assert.Equal(["check-ref-format", "--branch", "feature/login"], stub.Calls[0].Arguments);
        Assert.Equal(["switch", "-c", "feature/login"], stub.Calls[1].Arguments);
    }

    [Fact]
    public async Task ABranchNameGitRefusesNeverReachesSwitch()
    {
        var stub = new StubGit().Fails("fatal: 'bad name' is not a valid branch name", 128);

        var error = await Assert.ThrowsAsync<GitException>(
            () => stub.Git.CreateBranchAsync("C:/repo", "bad name"));

        Assert.Contains("not a valid branch name", error.Message);
        Assert.Single(stub.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-f")]
    [InlineData("--force")]
    public async Task ANameThatWouldBeReadAsAnOptionIsRefusedHere(string name)
    {
        // check-ref-format has no -- of its own, so it answers a leading dash with its usage
        // text rather than with an explanation. Caught first, it gets a sentence instead.
        var stub = new StubGit();

        await Assert.ThrowsAsync<GitException>(() => stub.Git.ValidBranchNameAsync("C:/repo", name));

        Assert.Empty(stub.Calls);
    }

    [Fact]
    public async Task TakingABranchFromTheServerNamesTheRemoteRefRatherThanGuessing()
    {
        // A bare name is only guessed when exactly one remote has it, so the same click would
        // work on a one-remote repository and fail on a two-remote one.
        var stub = new StubGit().Says("");

        await stub.Git.TrackBranchAsync("C:/repo", "origin/feature/login");

        Assert.Equal(["switch", "--track", "origin/feature/login"], stub.LastArguments);
    }

    [Fact]
    public async Task DeletingABranchRefusesUnmergedWorkUnlessForcedExplicitly()
    {
        // -d is git declining to throw away commits that are not reachable from anywhere else.
        // That default is the protection, so force has to be asked for by name.
        var stub = new StubGit().Says("").Says("");

        await stub.Git.DeleteBranchAsync("C:/repo", "spike");
        Assert.Equal(["branch", "-d", "--", "spike"], stub.LastArguments);

        await stub.Git.DeleteBranchAsync("C:/repo", "spike", force: true);
        Assert.Equal(["branch", "-D", "--", "spike"], stub.LastArguments);
    }

    [Fact]
    public async Task RenamingChecksTheNewNameAndPassesBothAfterTheDoubleDash()
    {
        var stub = new StubGit().Says("renamed\n").Says("");

        await stub.Git.RenameBranchAsync("C:/repo", "old", "renamed");

        Assert.Equal(["check-ref-format", "--branch", "renamed"], stub.Calls[0].Arguments);
        Assert.Equal(["branch", "-m", "--", "old", "renamed"], stub.Calls[1].Arguments);
    }

    [Fact]
    public async Task BranchesAreListedWithTheirFullRefnames()
    {
        var stub = new StubGit().Says("");

        await stub.Git.BranchesAsync("C:/repo");

        Assert.Equal("for-each-ref", stub.LastArguments[0]);
        Assert.Contains("refs/heads", stub.LastArguments);
        Assert.Contains("refs/remotes", stub.LastArguments);
        Assert.Contains(stub.LastArguments, a => a.StartsWith("--format=%(refname)"));
    }

    [Fact]
    public void WhatAFailedCommandSaysPrefersTheStreamGitExplainsItselfOn()
    {
        // Git writes progress to stderr on success and explanations to stderr on failure, so a
        // non-empty stderr is not itself a failure - but when there is a failure, that is where
        // the sentence worth showing is.
        Assert.Equal("fatal: bad object", new GitResult(128, "", "fatal: bad object\n").Message);
        Assert.Equal("some output", new GitResult(1, "some output\n", "   ").Message);
        Assert.Equal("git exited with code 1.", new GitResult(1, "", "").Message);
    }

    [Fact]
    public void TheCommandCanBeShownAsAPersonWouldHaveTypedIt()
    {
        Assert.Equal(
            "git commit --cleanup=strip -m \"a message with spaces\"",
            LocalGit.Describe(["commit", "--cleanup=strip", "-m", "a message with spaces"]));
    }
}
