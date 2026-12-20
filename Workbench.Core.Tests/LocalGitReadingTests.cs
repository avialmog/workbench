namespace Workbench.Core.Tests;

/// <summary>
/// What this program makes of git's machine-readable output.
///
/// Porcelain v2 is a format with no delimiters inside a record and a path that is always last,
/// so almost every mistake available here is an off-by-one that produces a plausible-looking
/// wrong answer rather than a crash: a rename read as two files, a path truncated at its first
/// space, a status letter read from the wrong half of the pair. Each of those is a test below.
/// </summary>
public class LocalGitReadingTests
{
    /// <summary>Builds the NUL-separated output git produces for <c>-z</c>.</summary>
    private static string Porcelain(params string[] records) =>
        string.Concat(records.Select(r => r + "\0"));

    private const string OnMain =
        "# branch.oid a2fa587f23b7b63a750372c569a09893f3bb3c56\0# branch.head main\0";

    private const string Tracking = "# branch.upstream origin/main\0";

    [Fact]
    public void TheBranchAndItsDistanceComeFromTheHeaders()
    {
        var status = LocalGit.ReadStatus("C:/repo",
            OnMain + Tracking + "# branch.ab +2 -3\0");

        Assert.Equal("main", status.Branch);
        Assert.Equal("origin/main", status.Upstream);
        Assert.Equal(2, status.Ahead);
        Assert.Equal(3, status.Behind);
        Assert.Equal("a2fa587", status.ShortCommit);
        Assert.True(status.IsClean);
    }

    [Fact]
    public void BehindIsAPositiveNumberEvenThoughGitWritesItWithAMinus()
    {
        // "+0 -3" is a branch three commits behind, not minus three ahead. Read as a signed
        // number straight into a count, it makes "3 to pull" render as "-3 to pull".
        var status = LocalGit.ReadStatus("C:/repo", OnMain + Tracking + "# branch.ab +0 -3\0");

        Assert.Equal(0, status.Ahead);
        Assert.Equal(3, status.Behind);
        Assert.True(status.CanPull);
        Assert.False(status.CanPush);
    }

    [Fact]
    public void ABranchWithNoUpstreamIsNeitherAheadNorBehindButCanStillBePushed()
    {
        // Git omits branch.upstream and branch.ab entirely. Nothing to be ahead of - and the
        // push is exactly what would give it an upstream, so the button must not be dead.
        var status = LocalGit.ReadStatus("C:/repo", OnMain);

        Assert.False(status.HasUpstream);
        Assert.Equal(0, status.Ahead);
        Assert.False(status.CanPull);
        Assert.True(status.CanPush);
    }

    [Fact]
    public void TheIndexAndTheWorkingTreeAreReadFromTheirOwnHalvesOfTheCode()
    {
        // "MM" is staged *and* since modified again. Reading either letter for both halves
        // loses one of the two facts the staging area exists to keep apart.
        var status = LocalGit.ReadStatus("C:/repo", OnMain + Porcelain(
            "1 M. N... 100644 100644 100644 aaa bbb staged.cs",
            "1 .M N... 100644 100644 100644 aaa bbb dirty.cs",
            "1 MM N... 100644 100644 100644 aaa bbb both.cs"));

        var staged = status.Changes[0];
        Assert.True(staged.IsStaged);
        Assert.False(staged.HasWorktreeChanges);

        var dirty = status.Changes[1];
        Assert.False(dirty.IsStaged);
        Assert.True(dirty.HasWorktreeChanges);

        var both = status.Changes[2];
        Assert.True(both.IsStaged);
        Assert.True(both.HasWorktreeChanges);

        Assert.Equal(2, status.StagedCount);
        Assert.Equal(2, status.UnstagedCount);
    }

    [Fact]
    public void ARenameTakesItsOriginalPathFromTheFollowingRecord()
    {
        // The one place porcelain v2 spends two NUL-terminated fields on one file. Read as one,
        // the original path becomes a phantom entry in the list - a file that does not exist,
        // offered for staging.
        var status = LocalGit.ReadStatus("C:/repo", OnMain + Porcelain(
            "2 R. N... 100644 100644 100644 aaa bbb R100 Workbench.Core/LocalGit.cs",
            "Workbench.Core/Git.cs"));

        var change = Assert.Single(status.Changes);
        Assert.Equal("Workbench.Core/LocalGit.cs", change.Path);
        Assert.Equal("Workbench.Core/Git.cs", change.RenamedFrom);
        Assert.Equal("Workbench.Core/Git.cs → Workbench.Core/LocalGit.cs", change.Display);
        Assert.True(change.IsStaged);
    }

    [Fact]
    public void TwoRenamesInARowDoNotEatEachOther()
    {
        // Consuming the next record has to advance the cursor past it as well as read it.
        // Advancing by one instead of two reads the second rename's record as a path.
        var status = LocalGit.ReadStatus("C:/repo", OnMain + Porcelain(
            "2 R. N... 100644 100644 100644 aaa bbb R100 new-one.cs", "old-one.cs",
            "2 R. N... 100644 100644 100644 aaa bbb R100 new-two.cs", "old-two.cs",
            "1 .M N... 100644 100644 100644 aaa bbb untouched.cs"));

        Assert.Equal(3, status.Changes.Count);
        Assert.Equal("old-one.cs", status.Changes[0].RenamedFrom);
        Assert.Equal("old-two.cs", status.Changes[1].RenamedFrom);
        Assert.Null(status.Changes[2].RenamedFrom);
        Assert.Equal("untouched.cs", status.Changes[2].Path);
    }

    [Fact]
    public void APathContainingSpacesSurvives()
    {
        // The path is the last field and may contain anything but NUL, so it is split off by
        // counting the fixed fields rather than by splitting on every space.
        var status = LocalGit.ReadStatus("C:/repo", OnMain + Porcelain(
            "1 .M N... 100644 100644 100644 aaa bbb docs/architecture notes.md"));

        Assert.Equal("docs/architecture notes.md", Assert.Single(status.Changes).Path);
    }

    [Fact]
    public void ANonAsciiPathArrivesAsItself()
    {
        // The reason the command asks for -z. Without it git writes the path quoted and
        // backslash-escaped, and handing that string back to git names a file that is not there.
        var status = LocalGit.ReadStatus("C:/repo", OnMain + Porcelain(
            "1 .M N... 100644 100644 100644 aaa bbb docs/הערות.md"));

        Assert.Equal("docs/הערות.md", Assert.Single(status.Changes).Path);
    }

    [Fact]
    public void UntrackedAndIgnoredAreNotTheSameThing()
    {
        var status = LocalGit.ReadStatus("C:/repo", OnMain + Porcelain(
            "? new-file.cs",
            "! bin/Workbench.dll"));

        Assert.Equal(1, status.UntrackedCount);
        Assert.True(status.Changes[1].IsIgnored);

        // Ignored files are not pending work, so they must not reach the count on the tab.
        Assert.Equal(1, status.PendingCount);
        Assert.False(status.Changes[0].IsStaged);
    }

    [Fact]
    public void AConflictedFileIsNeitherStagedNorCommittable()
    {
        // Git reports "UU" for both halves of a conflict. Read as ordinary letters it looks like
        // a file that is staged and modified, and the commit button comes alive mid-merge.
        var status = LocalGit.ReadStatus("C:/repo", OnMain + Porcelain(
            "u UU N... 100644 100644 100644 100644 aaa bbb ccc Workbench.Core/Models.cs",
            "1 M. N... 100644 100644 100644 aaa bbb other.cs"));

        var conflict = status.Changes[0];
        Assert.True(conflict.IsConflicted);
        Assert.False(conflict.IsStaged);
        Assert.Equal("Workbench.Core/Models.cs", conflict.Path);

        Assert.Equal(1, status.ConflictCount);
        Assert.False(status.CanCommit);
    }

    [Fact]
    public void ADetachedHeadSaysSoRatherThanNamingABranch()
    {
        var status = LocalGit.ReadStatus("C:/repo",
            "# branch.oid a2fa587f23b7b63a750372c569a09893f3bb3c56\0# branch.head (detached)\0");

        Assert.True(status.IsDetached);
        Assert.False(status.CanPush);
    }

    [Fact]
    public void ARepositoryWithNoCommitsYetIsReadAsSuch()
    {
        // git init and nothing else: branch.oid is the word "(initial)", not a hash. Shortened
        // blindly to seven characters it renders as "(initia".
        var status = LocalGit.ReadStatus("C:/repo",
            "# branch.oid (initial)\0# branch.head main\0" + Porcelain("? README.md"));

        Assert.False(status.HasCommits);
        Assert.Equal("(initial)", status.ShortCommit);
        Assert.False(status.CanPush);
    }

    [Fact]
    public void AStatusLetterThisProgramDoesNotKnowIsNotAFailure()
    {
        // Git has added letters to this field before. An unknown one should leave the file in
        // the list, visible, rather than throw away the row or take down the refresh.
        var status = LocalGit.ReadStatus("C:/repo", OnMain + Porcelain(
            "1 Z. N... 100644 100644 100644 aaa bbb strange.cs"));

        var change = Assert.Single(status.Changes);
        Assert.Equal(FileState.Unknown, change.Index);
        Assert.True(change.IsStaged);
    }

    [Fact]
    public void ATruncatedRecordIsSkippedRatherThanIndexedPast()
    {
        var status = LocalGit.ReadStatus("C:/repo", OnMain + Porcelain(
            "1 .M N... 100644",
            "1 .M N... 100644 100644 100644 aaa bbb real.cs"));

        Assert.Equal("real.cs", Assert.Single(status.Changes).Path);
    }

    [Fact]
    public void TheLogIsReadFieldByField()
    {
        var commits = LocalGit.ReadLog(
            "a2fa587f\u001fa2fa587\u001favi\u001f2026-12-19T15:42:52+02:00\u001fRead the project's pull requests\u001e\n" +
            "2bc8669a\u001f2bc8669\u001favi\u001f2026-12-18T08:59:18+02:00\u001fChoose the theme and the accent colour\u001e\n");

        Assert.Equal(2, commits.Count);
        Assert.Equal("a2fa587", commits[0].ShortHash);
        Assert.Equal("avi", commits[0].Author);
        Assert.Equal("Read the project's pull requests", commits[0].Subject);
        Assert.Equal(new DateTimeOffset(2026, 12, 19, 15, 42, 52, TimeSpan.FromHours(2)), commits[0].When);

        // The newline git puts between records belongs to neither of them.
        Assert.Equal("2bc8669a", commits[1].Hash);
    }

    [Fact]
    public void ASubjectKeepsItsPunctuationAndItsSpaces()
    {
        var commits = LocalGit.ReadLog(
            "aaa\u001faaa\u001fdana\u001f2026-12-19T15:42:52+02:00\u001fFix: don't split on spaces, or tabs\u001e");

        Assert.Equal("Fix: don't split on spaces, or tabs", Assert.Single(commits).Subject);
    }

    [Fact]
    public void AnEmptyLogIsNoCommitsRatherThanOneBlankOne()
    {
        Assert.Empty(LocalGit.ReadLog(""));
        Assert.Empty(LocalGit.ReadLog("\n"));
    }

    [Fact]
    public void ADateGitWroteInAShapeThisCannotParseDoesNotLoseTheCommit()
    {
        var commit = Assert.Single(LocalGit.ReadLog("aaa\u001faaa\u001fdana\u001fnot-a-date\u001fStill a commit\u001e"));

        Assert.Equal("Still a commit", commit.Subject);
        Assert.Equal(DateTimeOffset.MinValue, commit.When);
    }

    [Fact]
    public void BranchesCarryTheirUpstreamAndWhichOneIsCurrent()
    {
        var branches = LocalGit.ReadBranches(
            "refs/heads/main\tmain\torigin/main\t*\t\n" +
            "refs/heads/spike\tspike\t\t \t\n" +
            "refs/heads/release\trelease\torigin/release\t \t\n");

        Assert.Equal(3, branches.Count);

        Assert.Equal("main", branches[0].Name);
        Assert.True(branches[0].IsCurrent);
        Assert.Equal("origin/main", branches[0].Upstream);
        Assert.False(branches[0].IsRemote);

        // An empty upstream field is "tracks nothing", not a branch called "".
        Assert.Null(branches[1].Upstream);
        Assert.False(branches[1].IsCurrent);
    }

    [Fact]
    public void ARemoteTrackingBranchIsMarkedAsOneAndKnowsItsLocalName()
    {
        var branches = LocalGit.ReadBranches(
            "refs/heads/main\tmain\torigin/main\t*\t\n" +
            "refs/remotes/origin/feature/login\torigin/feature/login\t\t \t\n");

        Assert.False(branches[0].IsRemote);
        Assert.True(branches[1].IsRemote);

        // What it would be called here. Only the first segment is the remote's name - a branch
        // called feature/login must not become "login".
        Assert.Equal("feature/login", branches[1].LocalName);
        Assert.Equal("main", branches[0].LocalName);
    }

    [Fact]
    public void TheRemotesOwnHeadPointerIsNotABranch()
    {
        // origin/HEAD is a symbolic ref at whichever branch the server defaults to. Listed as a
        // branch it looks like a second copy of that branch, and switching to it detaches HEAD.
        var branches = LocalGit.ReadBranches(
            "refs/heads/main\tmain\torigin/main\t*\t\n" +
            "refs/remotes/origin/HEAD\torigin/HEAD\t\t \trefs/remotes/origin/main\n" +
            "refs/remotes/origin/main\torigin/main\t\t \t\n");

        Assert.Equal(2, branches.Count);
        Assert.DoesNotContain(branches, b => b.Name == "origin/HEAD");
    }

    [Fact]
    public void ALocalBranchWhoseNameLooksLikeARemoteOneIsStillLocal()
    {
        // "origin/thing" is a legal local branch name. Told apart by the full refname, which is
        // the reason for-each-ref is asked for it; the short name alone cannot distinguish them.
        var branches = LocalGit.ReadBranches(
            "refs/heads/origin/thing\torigin/thing\t\t \t\n");

        Assert.False(Assert.Single(branches).IsRemote);
    }
}
