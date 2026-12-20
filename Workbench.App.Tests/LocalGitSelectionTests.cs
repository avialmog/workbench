using System.Collections.Specialized;
using Workbench.App.ViewModels;
using Workbench.Core;

namespace Workbench.App.Tests;

/// <summary>
/// The branch list, and the things about it that are invisible until they are already wrong.
///
/// Clearing a collection a list is bound to drops that list's selection, and the selection here
/// is what Switch, Rename and Delete act on. A refresh that rebuilt the list every time would
/// take the chosen branch out from under whoever was about to press one of them - and the
/// refresh happens after every command, so it would do it constantly.
/// </summary>
public class LocalGitSelectionTests
{
    private static readonly GitBranch[] Three =
    [
        new("main", "origin/main", true),
        new("release", "origin/release", false),
        new("origin/spike", null, false, IsRemote: true),
    ];

    private static LocalGitViewModel Showing(params GitBranch[] branches)
    {
        var model = new LocalGitViewModel(new Session());

        // A repository has to be open for any of the buttons to be live at all. Without this the
        // three tests below pass whatever the rules say, because CanAct is false and every answer
        // is already no - which is how they were written the first time.
        model.Repository = new RepositoryStatus("C:/repo", "main", "a2fa587", "origin/main", 0, 0, []);

        model.ShowBranches(branches);
        return model;
    }

    [Fact]
    public void ARefreshThatChangesNothingDoesNotTouchTheList()
    {
        var model = Showing(Three);
        model.SelectedBranch = model.Branches[1];

        var rebuilds = 0;
        ((INotifyCollectionChanged)model.Branches).CollectionChanged += (_, _) => rebuilds++;

        model.ShowBranches(Three);

        Assert.Equal(0, rebuilds);
        Assert.Equal("release", model.SelectedBranch!.Branch.Name);
    }

    [Fact]
    public void WhenTheBranchesDoChangeTheSelectionIsFoundAgainByName()
    {
        // Every row is a new object after a rebuild, so the old one is never found by identity.
        var model = Showing(Three);
        model.SelectedBranch = model.Branches[1];

        model.ShowBranches([.. Three, new GitBranch("extra", null, false)]);

        Assert.Equal(4, model.Branches.Count);
        Assert.Equal("release", model.SelectedBranch!.Branch.Name);
    }

    [Fact]
    public void ASelectedBranchThatIsGoneFallsBackToTheOneYouAreOn()
    {
        // What happens right after deleting the selected branch: the refresh must land somewhere
        // sensible rather than on nothing, or the buttons go dead with no explanation.
        var model = Showing(Three);
        model.SelectedBranch = model.Branches[1];

        model.ShowBranches([Three[0], Three[2]]);

        Assert.Equal("main", model.SelectedBranch!.Branch.Name);
        Assert.True(model.SelectedBranch.Branch.IsCurrent);
    }

    [Fact]
    public void TheBranchYouAreOnIsSelectedToBeginWith()
    {
        var model = Showing(Three);

        Assert.Equal("main", model.SelectedBranch!.Branch.Name);
    }

    [Fact]
    public void ABranchOnlyOnTheServerIsListedUnderTheNameItWouldHaveHere()
    {
        var model = Showing(Three);
        var remote = model.Branches[2];

        Assert.Equal("spike", remote.Name);
        Assert.Equal("origin/spike", remote.Branch.Name);
    }

    [Fact]
    public void TheSwitchButtonSaysSomethingElseForABranchThatIsNotHereYet()
    {
        var model = Showing(Three);

        model.SelectedBranch = model.Branches[1];
        var local = model.SwitchLabel;

        model.SelectedBranch = model.Branches[2];

        Assert.NotEqual(local, model.SwitchLabel);
    }

    [Fact]
    public void RenameAndDeleteAreRefusedForABranchThatIsOnlyOnTheServer()
    {
        // There is no local branch to rename, and deleting it would be a push. This tab does not
        // delete anything on a server.
        var model = Showing(Three);
        model.BranchName = "whatever";

        model.SelectedBranch = model.Branches[2];

        Assert.False(model.CanRenameSelected);
        Assert.False(model.CanDeleteSelected);
    }

    [Fact]
    public void TheBranchYouAreStandingOnCannotBeDeletedOrSwitchedTo()
    {
        // git refuses both, and a live button that always fails is worse than a dead one.
        var model = Showing(Three);

        model.SelectedBranch = model.Branches[0];

        Assert.False(model.CanDeleteSelected);
        Assert.False(model.CanSwitchToSelected);
    }

    [Fact]
    public void TheUpstreamOfALocalBranchIsNotListedAsABranchToFetch()
    {
        // origin/main under main, under the same name, reads as a second branch waiting to be
        // brought here - when it is simply where main is pushed to.
        var model = Showing(
            new GitBranch("main", "origin/main", true),
            new GitBranch("origin/main", null, false, IsRemote: true));

        var only = Assert.Single(model.Branches);
        Assert.Equal("main", only.Name);
        Assert.False(only.Branch.IsRemote);
    }

    [Fact]
    public void ARemoteBranchIsHiddenWhenALocalOneOfTheSameNameExistsEvenWithoutTracking()
    {
        // A local branch made with "git branch spike" before the remote one was fetched tracks
        // nothing, so the upstream test alone would not catch this one.
        var model = Showing(
            new GitBranch("main", "origin/main", true),
            new GitBranch("spike", null, false),
            new GitBranch("origin/spike", null, false, IsRemote: true),
            new GitBranch("origin/main", null, false, IsRemote: true));

        Assert.Equal(["main", "spike"], model.Branches.Select(row => row.Name));
    }

    [Fact]
    public void ARemoteBranchTrackedUnderADifferentLocalNameIsStillNotOffered()
    {
        var model = Showing(
            new GitBranch("main", "origin/main", true),
            new GitBranch("my-work", "origin/feature/login", false),
            new GitBranch("origin/feature/login", null, false, IsRemote: true));

        Assert.Equal(["main", "my-work"], model.Branches.Select(row => row.Name));
    }

    [Fact]
    public void ABranchThatIsGenuinelyOnlyOnTheServerIsOffered()
    {
        var model = Showing(
            new GitBranch("main", "origin/main", true),
            new GitBranch("origin/main", null, false, IsRemote: true),
            new GitBranch("origin/feature/login", null, false, IsRemote: true));

        Assert.Equal(["main", "feature/login"], model.Branches.Select(row => row.Name));
        Assert.True(model.Branches[1].Branch.IsRemote);
    }

    [Fact]
    public void TheBranchYouAreOnComesFirstAndWhatIsNotHereComesLast()
    {
        var model = Showing(
            new GitBranch("alpha", null, false),
            new GitBranch("zulu", null, true),
            new GitBranch("origin/omega", null, false, IsRemote: true));

        Assert.Equal(["zulu", "alpha", "omega"], model.Branches.Select(row => row.Name));
    }

    [Fact]
    public void NothingThatNeedsANameIsOfferedWithoutOne()
    {
        var model = Showing(Three);
        model.SelectedBranch = model.Branches[1];

        Assert.False(model.CanCreateBranch);
        Assert.False(model.CanRenameSelected);

        model.BranchName = "   ";
        Assert.False(model.CanCreateBranch);
    }
}
