using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Workbench.Core;

namespace Workbench.App.ViewModels;

/// <summary>
/// One local repository, read and written by running git.
///
/// This is the only tab that writes anything. Everything else in this program reads a server with
/// a read-only token, and the worst a mistake there can do is show the wrong rows; here a wrong
/// button changes a repository on disk. Three rules follow from that and are worth stating where
/// they can be checked:
///
/// First, every command is git's, run with the person's own config and credential helper -
/// nothing here reimplements git, so nothing here can disagree with what they would see in a
/// shell. Second, no command is destructive: this tab stages, commits, fetches, fast-forwards,
/// pushes and switches branches, and it does not reset, discard, force, amend or delete. Every
/// one of those is recoverable or refused. Third, the one command that leaves the machine - the
/// push - asks first, and says exactly what it is about to push and to where.
/// </summary>
public partial class LocalGitViewModel(Session session) : ViewModelBase
{
    private readonly LocalGit git = new(new GitProcessRunner());
    private CancellationTokenSource? inFlight;

    /// <summary>
    /// Suppresses the reload that a selection change normally triggers. Replacing a ComboBox's
    /// items drives its selection to -1 and writes that back through the binding, so rebuilding
    /// the repository list would otherwise fire a load of a repository nobody chose.
    /// </summary>
    private bool quiet;

    public ObservableCollection<RepositoryChoice> Repositories { get; } = [];
    public ObservableCollection<ChangeRow> Changes { get; } = [];
    public ObservableCollection<CommitRow> History { get; } = [];
    public ObservableCollection<BranchRow> Branches { get; } = [];

    [ObservableProperty] public partial int RepositoryIndex { get; set; }

    /// <summary>The branch the four buttons under the list act on.</summary>
    [ObservableProperty] public partial BranchRow? SelectedBranch { get; set; }

    /// <summary>The box that names a new branch, and the new name when renaming one.</summary>
    [ObservableProperty] public partial string BranchName { get; set; } = "";
    [ObservableProperty] public partial string CommitMessage { get; set; } = "";
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string? Notice { get; set; }
    [ObservableProperty] public partial string Status { get; set; } =
        Localization.Strings["lgStatusNoRepositories"];

    /// <summary>
    /// The question on screen, if any. Non-null is what makes the confirmation bar visible, so
    /// there is no second flag to get out of step with it.
    ///
    /// Two things go through here, and they are the two that deserve it: the push, because it is
    /// the only thing this tab does that other people see, and deleting a branch, because it is
    /// the only thing it does that cannot be undone.
    /// </summary>
    [ObservableProperty] public partial string? Pending { get; set; }

    /// <summary>The word on the button that would go ahead - "Push", "Delete", "Delete anyway".</summary>
    [ObservableProperty] public partial string PendingLabel { get; set; } = "";

    private Func<string, Task<GitResult>>? pendingAction;

    /// <summary>The last status git reported, or null before the first read.</summary>
    [ObservableProperty] public partial RepositoryStatus? Repository { get; set; }

    public bool HasRepositories => Repositories.Count > 0;

    public bool HasRepository => Repository is not null;

    /// <summary>
    /// How many paths are uncommitted, for the tab header - the one number on this tab worth
    /// seeing without opening it.
    /// </summary>
    public int PendingCount => Repository?.PendingCount ?? 0;

    public bool HasPending => PendingCount > 0;

    // ---- what the header says ----------------------------------------------------------------

    public string BranchLabel => Repository switch
    {
        null => "",
        { IsDetached: true } => Text["lgDetached"],
        var status => status.Branch,
    };

    public string UpstreamLabel => Repository switch
    {
        null or { HasUpstream: false } => Text["lgNoUpstream"],
        var status => status.Upstream!,
    };

    /// <summary>
    /// The two distances as arrows. Written as one string rather than two labels because they are
    /// read together - "↑2 ↓3" is one fact about where this branch stands, and splitting it puts
    /// a gap between the two halves of a sentence.
    /// </summary>
    public string DistanceLabel => Repository is { HasUpstream: true } status
        ? $"↑{status.Ahead} ↓{status.Behind}"
        : "";

    public string CommitLabel => Repository?.ShortCommit ?? "";

    public bool CanCommit => !IsBusy && Repository is { CanCommit: true } &&
                             !string.IsNullOrWhiteSpace(CommitMessage);

    public bool CanPush => !IsBusy && Repository is { CanPush: true };

    public bool CanPull => !IsBusy && Repository is { CanPull: true };

    public bool CanAct => !IsBusy && HasRepository;

    public bool CanStageAll => CanAct && Repository!.Changes.Any(c => c.HasWorktreeChanges || c.IsUntracked);

    public bool CanUnstageAll => CanAct && Repository!.StagedCount > 0;

    public bool HasBranchName => !string.IsNullOrWhiteSpace(BranchName);

    public bool CanCreateBranch => CanAct && HasBranchName;

    /// <summary>Switching to the branch you are already on is a command that does nothing.</summary>
    public bool CanSwitchToSelected => CanAct && SelectedBranch is { Branch.IsCurrent: false };

    /// <summary>
    /// A remote-tracking branch has no name here to rename, and deleting it would be a push, not
    /// a local operation - this tab does not delete anything on a server.
    /// </summary>
    public bool CanRenameSelected => CanAct && HasBranchName && SelectedBranch is { Branch.IsRemote: false };

    public bool CanDeleteSelected =>
        CanAct && SelectedBranch is { Branch.IsRemote: false, Branch.IsCurrent: false };

    /// <summary>
    /// "Switch" for a branch that is here, "Get from server" for one that is not. One button
    /// rather than two, because from where a person is standing it is one intention.
    /// </summary>
    public string SwitchLabel =>
        SelectedBranch is { Branch.IsRemote: true } ? Text["lgGetFromServer"] : Text["lgSwitch"];

    /// <summary>The command a push would run, shown beside the button that would run it.</summary>
    public string PushCommandText => Repository is { } status
        ? LocalGit.Describe(LocalGit.PushArguments(status))
        : "";

    private string? Root => Repository?.Root
                            ?? (RepositoryIndex >= 0 && RepositoryIndex < Repositories.Count
                                ? Repositories[RepositoryIndex].Path
                                : null);

    // ---- loading -----------------------------------------------------------------------------

    partial void OnRepositoryIndexChanged(int value)
    {
        // -1 is a ComboBox announcing that its items were replaced, not a person choosing a
        // repository. Reloading on it throws away the one that is open and reads another.
        if (quiet || value < 0) return;
        Repository = null;
        ClearPending();
        _ = LoadAsync();
    }

    partial void OnCommitMessageChanged(string value) => OnPropertyChanged(nameof(CanCommit));

    partial void OnIsBusyChanged(bool value) => RaiseButtons();

    partial void OnRepositoryChanged(RepositoryStatus? value)
    {
        OnPropertyChanged(nameof(HasRepository));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(HasPending));
        OnPropertyChanged(nameof(BranchLabel));
        OnPropertyChanged(nameof(UpstreamLabel));
        OnPropertyChanged(nameof(DistanceLabel));
        OnPropertyChanged(nameof(CommitLabel));
        OnPropertyChanged(nameof(PushCommandText));
        RaiseButtons();
    }

    partial void OnBranchNameChanged(string value)
    {
        OnPropertyChanged(nameof(HasBranchName));
        RaiseButtons();
    }

    partial void OnSelectedBranchChanged(BranchRow? value)
    {
        OnPropertyChanged(nameof(SwitchLabel));
        RaiseButtons();
    }

    private void RaiseButtons()
    {
        OnPropertyChanged(nameof(CanCreateBranch));
        OnPropertyChanged(nameof(CanSwitchToSelected));
        OnPropertyChanged(nameof(CanRenameSelected));
        OnPropertyChanged(nameof(CanDeleteSelected));
        OnPropertyChanged(nameof(CanCommit));
        OnPropertyChanged(nameof(CanPush));
        OnPropertyChanged(nameof(CanPull));
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(CanStageAll));
        OnPropertyChanged(nameof(CanUnstageAll));
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (Repositories.Count == 0)
        {
            Status = Text["lgStatusNoRepositories"];
            Clear();
            return;
        }

        var chosen = Repositories[Math.Clamp(RepositoryIndex, 0, Repositories.Count - 1)].Path;

        var previous = inFlight;
        inFlight = new CancellationTokenSource();
        var token = inFlight.Token;
        previous?.Cancel();
        previous?.Dispose();

        IsBusy = true;
        Error = null;
        try
        {
            // Read in order rather than together. Three gits at once on one repository is three
            // processes contending for the same index, and the whole read takes milliseconds.
            var status = await git.StatusAsync(chosen, token);
            var history = await git.LogAsync(chosen, 25, token);
            var branches = await git.BranchesAsync(chosen, token);

            if (token.IsCancellationRequested) return;

            Repository = status;

            Changes.Clear();
            foreach (var change in status.Changes.Where(c => !c.IsIgnored))
                Changes.Add(new ChangeRow(change, this));

            History.Clear();
            foreach (var commit in history) History.Add(new CommitRow(commit));

            ShowBranches(branches);

            Status = status.IsClean
                ? Text["lgStatusClean"]
                : Text.Format("lgStatusSummary",
                    status.StagedCount, status.UnstagedCount, status.UntrackedCount);

            if (status.ConflictCount > 0)
                Status = Text.Format("lgStatusConflicts", status.ConflictCount);
        }
        catch (OperationCanceledException)
        {
        }
        catch (GitException error)
        {
            Error = error.Message;
            Status = Text["lgStatusFailed"];
            Clear();
        }
        finally
        {
            if (!token.IsCancellationRequested) IsBusy = false;
        }
    }

    /// <summary>
    /// Fills the branch list, and leaves it alone when it has not changed.
    ///
    /// Leaving it alone is the point. Clearing the collection a list is bound to drops that
    /// list's selection, and the selection here is what the Switch, Rename and Delete buttons
    /// act on - so a refresh that rebuilt the list every time would take the chosen branch out
    /// from under whoever was about to press one of them. Most refreshes change nothing about
    /// the branches, and GitBranch is a record, so the comparison is the whole answer for them.
    ///
    /// When they have genuinely changed the selection is restored by name, because every row is
    /// a new object afterwards and the old one will never be found by identity.
    /// </summary>
    internal void ShowBranches(IReadOnlyList<GitBranch> branches)
    {
        var wanted = Arrange(branches);

        if (Branches.Select(row => row.Branch).SequenceEqual(wanted)) return;

        var chosen = SelectedBranch?.Branch.Name;

        Branches.Clear();
        foreach (var branch in wanted) Branches.Add(new BranchRow(branch));

        SelectedBranch =
            Branches.FirstOrDefault(row => row.Branch.Name == chosen)
            ?? Branches.FirstOrDefault(row => row.Branch.IsCurrent);
    }

    /// <summary>
    /// The branches as the list shows them: the ones here, then the ones that are only there.
    ///
    /// A remote-tracking branch is dropped when the same branch already exists here, and that is
    /// not a tidying-up - it is the difference between the two things this list is for. Without
    /// it, origin/main appears beneath main under the same name and reads as a second branch
    /// waiting to be fetched, when it is simply where main is pushed to. The duplicate is
    /// recognised two ways: by the name it would take here, and by being some local branch's
    /// upstream, which covers a local branch that tracks a remote one of a different name.
    ///
    /// The order is the one a person reads in: where you are, then the rest of what is here, then
    /// what is not here yet.
    /// </summary>
    private static List<GitBranch> Arrange(IReadOnlyList<GitBranch> branches)
    {
        var here = branches.Where(b => !b.IsRemote).ToList();

        var names = here.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        var upstreams = here.Where(b => b.Upstream is not null)
            .Select(b => b.Upstream!)
            .ToHashSet(StringComparer.Ordinal);

        var elsewhere = branches
            .Where(b => b.IsRemote && !names.Contains(b.LocalName) && !upstreams.Contains(b.Name))
            .OrderBy(b => b.Name, StringComparer.CurrentCulture);

        return
        [
            .. here.OrderByDescending(b => b.IsCurrent).ThenBy(b => b.Name, StringComparer.CurrentCulture),
            .. elsewhere,
        ];
    }

    private void Clear()
    {
        Repository = null;
        Changes.Clear();
        History.Clear();
        Branches.Clear();
        SelectedBranch = null;
        ClearPending();
    }

    // ---- staging -----------------------------------------------------------------------------

    internal Task StageAsync(GitChange change) =>
        RunAsync(root => git.StageAsync(root, [change.Path]));

    internal Task UnstageAsync(GitChange change) =>
        // The path as it is now. A rename is staged under its new name, which is the one git
        // answers to; asking it to unstage the old name is asking about a file that is not there.
        RunAsync(root => git.UnstageAsync(root, [change.Path]));

    [RelayCommand]
    private Task StageAll() => RunAsync(root => git.StageAsync(root,
        Repository!.Changes.Where(c => c.HasWorktreeChanges || c.IsUntracked)
            .Select(c => c.Path).ToArray()));

    [RelayCommand]
    private Task UnstageAll() => RunAsync(root => git.UnstageAsync(root,
        Repository!.Staged.Select(c => c.Path).ToArray()));

    [RelayCommand]
    private Task Commit() => RunAsync(async root =>
    {
        var result = await git.CommitAsync(root, CommitMessage.Trim());
        CommitMessage = "";
        return result;
    });

    // ---- the network -------------------------------------------------------------------------

    [RelayCommand]
    private Task Fetch() => RunAsync(root => git.FetchAsync(root));

    [RelayCommand]
    private Task Pull() => RunAsync(root => git.PullAsync(root));

    /// <summary>
    /// Asks before pushing.
    ///
    /// The push is the only thing this program does that other people see, so it is one of the
    /// two that stop and say what they are about to do. The question names the branch, the
    /// destination and the number of commits, because "push?" is a question nobody can answer.
    /// </summary>
    [RelayCommand]
    private void RequestPush()
    {
        if (Repository is not { } status) return;

        Ask(status.HasUpstream
                ? Text.Format("lgPushConfirm", status.Ahead, status.Branch, status.Upstream!)
                : Text.Format("lgPushConfirmNew", status.Branch),
            Text["lgPushConfirmYes"],
            root => git.PushAsync(root, status));
    }

    // ---- branches ----------------------------------------------------------------------------

    [RelayCommand]
    private Task CreateBranch() => RunAsync(async root =>
    {
        var result = await git.CreateBranchAsync(root, BranchName);
        BranchName = "";
        return result;
    });

    /// <summary>
    /// Moves to the selected branch, or makes it local first if it is only on the server.
    /// </summary>
    [RelayCommand]
    private Task SwitchToSelected() => RunAsync(root =>
        SelectedBranch!.Branch is { IsRemote: true } remote
            ? git.TrackBranchAsync(root, remote.Name)
            : git.SwitchAsync(root, SelectedBranch!.Branch.Name));

    [RelayCommand]
    private Task RenameSelected() => RunAsync(async root =>
    {
        var result = await git.RenameBranchAsync(root, SelectedBranch!.Branch.Name, BranchName);
        BranchName = "";
        return result;
    });

    /// <summary>
    /// Asks before deleting, and asks a second, differently worded time if git refuses.
    ///
    /// Deleting a branch is the only thing this tab does that cannot be undone from inside it,
    /// and git already draws the line in the right place: -d declines a branch whose commits are
    /// reachable from nowhere else. So the first question is the ordinary one, and the second is
    /// only reached when git has refused - it quotes git's own refusal and says what would be
    /// lost, rather than offering force as a checkbox beside the button.
    /// </summary>
    [RelayCommand]
    private void RequestDelete()
    {
        if (SelectedBranch is not { } row) return;

        Ask(Text.Format("lgDeleteAsk", row.Branch.Name),
            Text["lgDelete"],
            root => DeleteAsync(root, row.Branch.Name, force: false));
    }

    private async Task<GitResult> DeleteAsync(string root, string name, bool force)
    {
        try
        {
            return await git.DeleteBranchAsync(root, name, force);
        }
        catch (GitException refusal) when (!force && IsUnmerged(refusal.Message))
        {
            // Git's own sentence stays on screen beside the second question. It names the branch
            // and says the work is not merged, which is the fact the decision turns on.
            Error = refusal.Message;
            Ask(Text.Format("lgDeleteForceAsk", name),
                Text["lgDeleteForce"],
                again => DeleteAsync(again, name, force: true));

            return new GitResult(0, "", "");
        }
    }

    private static bool IsUnmerged(string message) =>
        message.Contains("not fully merged", StringComparison.OrdinalIgnoreCase);

    // ---- the confirmation bar ------------------------------------------------------------------

    private void Ask(string question, string label, Func<string, Task<GitResult>> action)
    {
        Pending = question;
        PendingLabel = label;
        pendingAction = action;
    }

    private void ClearPending()
    {
        Pending = null;
        PendingLabel = "";
        pendingAction = null;
    }

    [RelayCommand]
    private Task ConfirmPending()
    {
        if (pendingAction is not { } action) return Task.CompletedTask;

        ClearPending();
        return RunAsync(action);
    }

    [RelayCommand]
    private void CancelPending() => ClearPending();

    /// <summary>
    /// Runs one git command and then re-reads the repository.
    ///
    /// Re-reading is not optional. Every one of these changes what the window is showing, and a
    /// list left as it was after a commit is a list that says there are staged files when there
    /// are not - which is exactly when someone presses commit again.
    /// </summary>
    private async Task RunAsync(Func<string, Task<GitResult>> command)
    {
        if (Root is not { } root || IsBusy) return;

        IsBusy = true;
        Error = null;
        Notice = null;
        try
        {
            var result = await command(root);

            // Git's own words, including the ones it writes on success: "Everything up-to-date"
            // is the answer to "why did nothing happen", and inventing a sentence here would
            // lose it.
            // Only when git actually said something. GitResult.Message falls back to "git exited
            // with code 0" so that a failure is never reported as silence, and that sentence is
            // exactly the wrong thing to put in front of someone after a command that worked.
            Notice = string.IsNullOrWhiteSpace(result.Output) && string.IsNullOrWhiteSpace(result.Error)
                ? null
                : result.Message;
        }
        catch (GitException error)
        {
            Error = error.Message;
        }
        // Error is cleared at the top of this method and a command may have set it on purpose -
        // the refused delete does, so that git's refusal is still on screen under the second
        // question. Nothing below here may clear it again.
        finally
        {
            IsBusy = false;
        }

        // The reload clears Error, because its own failures belong there - so an error this
        // command meant to leave on screen has to be put back. The refused delete is the case
        // that needs it: git's refusal is the explanation for the question now being asked.
        var explained = Error;
        await LoadAsync();
        if (explained is not null && Error is null) Error = explained;
    }

    // ---- the rest of the window --------------------------------------------------------------

    public void OnSessionChanged()
    {
        var chosen = RepositoryIndex >= 0 && RepositoryIndex < Repositories.Count
            ? Repositories[RepositoryIndex].Path
            : null;

        quiet = true;
        try
        {
            Repositories.Clear();
            foreach (var path in session.Settings.Repositories)
                Repositories.Add(new RepositoryChoice(path));

            // Keep the repository that was open if the settings still list it; a save that added
            // an unrelated repository should not move this tab to a different one.
            var again = Repositories.ToList().FindIndex(r =>
                string.Equals(r.Path, chosen, StringComparison.OrdinalIgnoreCase));
            RepositoryIndex = Math.Max(0, again);
        }
        finally
        {
            quiet = false;
        }

        OnPropertyChanged(nameof(HasRepositories));
        Clear();
        Error = null;
        Notice = null;

        if (Repositories.Count == 0) Status = Text["lgStatusNoRepositories"];
        else _ = LoadAsync();
    }

    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        OnPropertyChanged(nameof(BranchLabel));
        OnPropertyChanged(nameof(UpstreamLabel));
        OnPropertyChanged(nameof(SwitchLabel));
        if (Repositories.Count == 0) Status = Text["lgStatusNoRepositories"];
        foreach (var row in Changes) row.Retranslate();
        foreach (var row in History) row.Retranslate();
        foreach (var row in Branches) row.Retranslate();
    }

    /// <summary>
    /// One branch in the list: the ones here, and the ones only on the server.
    /// </summary>
    public sealed partial class BranchRow(GitBranch branch) : ObservableObject
    {
        public GitBranch Branch { get; } = branch;

        private static Strings Text => Localization.Strings;

        /// <summary>
        /// The name as it would be here. A remote-tracking branch is listed under the name it
        /// would take locally rather than as origin/x, because that is the branch a person is
        /// asking for; where it came from is said beside it.
        /// </summary>
        public string Name => Branch.LocalName;

        public string Glyph => Branch.IsCurrent ? "●" : Branch.IsRemote ? "↓" : "·";

        public ChangeSignal Signal =>
            Branch.IsCurrent ? ChangeSignal.Staged
            : Branch.IsRemote ? ChangeSignal.Untracked
            : ChangeSignal.Ignored;

        /// <summary>Where this branch is, in words - never by the glyph's colour alone.</summary>
        public string Note =>
            Branch.IsCurrent ? Text["lgBranchCurrent"]
            : Branch.IsRemote ? Text["lgBranchOnServer"]
            : Branch.Upstream ?? Text["lgBranchLocalOnly"];

        public string Tip => Branch.IsRemote
            ? Text.Format("lgBranchFromTip", Branch.Name)
            : Branch.Upstream is { } tracking
                ? Text.Format("lgBranchTracksTip", Branch.Name, tracking)
                : Text.Format("lgBranchLocalTip", Branch.Name);

        public void Retranslate()
        {
            OnPropertyChanged(nameof(Note));
            OnPropertyChanged(nameof(Tip));
        }
    }

    /// <summary>One repository in the picker: the folder's name to read, its path to identify it.</summary>
    public sealed class RepositoryChoice(string path)
    {
        public string Path { get; } = path;

        /// <summary>
        /// The last segment, because that is what people call a repository. The full path stays
        /// available for the tooltip - two checkouts of one repository have the same last
        /// segment and only the path tells them apart.
        /// </summary>
        public string Name
        {
            get
            {
                var trimmed = Path.TrimEnd(System.IO.Path.DirectorySeparatorChar,
                    System.IO.Path.AltDirectorySeparatorChar);
                var name = System.IO.Path.GetFileName(trimmed);
                return string.IsNullOrEmpty(name) ? Path : name;
            }
        }
    }

    /// <summary>
    /// One changed path. A class rather than the record itself because the buttons on the row
    /// belong to it, and because the words on it have to re-read when the language changes.
    /// </summary>
    public sealed partial class ChangeRow(GitChange change, LocalGitViewModel owner) : ObservableObject
    {
        public GitChange Change { get; } = change;

        private static Strings Text => Localization.Strings;

        public string Path => Change.Display;

        public ChangeSignal Signal =>
            Change.IsConflicted ? ChangeSignal.Conflicted
            : Change.IsIgnored ? ChangeSignal.Ignored
            : Change.IsStaged ? ChangeSignal.Staged
            : Change.IsUntracked ? ChangeSignal.Untracked
            : ChangeSignal.Modified;

        public string Glyph => Signal switch
        {
            ChangeSignal.Conflicted => "✕",
            ChangeSignal.Staged => "✓",
            ChangeSignal.Untracked => "+",
            ChangeSignal.Ignored => "·",
            _ => "●",
        };

        /// <summary>
        /// Both halves of git's answer in words, and both are shown: a file can be staged as one
        /// thing and changed on disk as another, and a row that reports only one of those is a
        /// row that will surprise someone at the next commit.
        /// </summary>
        public string StateText => Change.IsConflicted
            ? Text["lgStateConflicted"]
            : Change.IsUntracked
                ? Text["lgStateUntracked"]
                : string.Join(" · ", Parts());

        private IEnumerable<string> Parts()
        {
            if (Change.IsStaged) yield return Text.Format("lgStateStagedAs", Word(Change.Index));
            if (Change.HasWorktreeChanges) yield return Text.Format("lgStateOnDisk", Word(Change.Worktree));
        }

        private static string Word(FileState state) => state switch
        {
            FileState.Modified => Text["lgFileModified"],
            FileState.Added => Text["lgFileAdded"],
            FileState.Deleted => Text["lgFileDeleted"],
            FileState.Renamed => Text["lgFileRenamed"],
            FileState.Copied => Text["lgFileCopied"],
            FileState.TypeChanged => Text["lgFileTypeChanged"],
            FileState.Untracked => Text["lgFileUntracked"],
            FileState.Ignored => Text["lgFileIgnored"],
            FileState.Unmodified => Text["lgFileUnmodified"],
            // Git has added letters to this field before. Saying so is better than a blank cell.
            _ => Text["lgFileUnknown"],
        };

        public bool CanStage => !Change.IsConflicted && (Change.HasWorktreeChanges || Change.IsUntracked);

        public bool CanUnstage => Change.IsStaged;

        /// <summary>
        /// The words on the two row buttons, as properties rather than as {app:Tr} in the
        /// template. Inside a row the markup extension binds against the row, which has no Text
        /// indexer - so it resolves to nothing and renders an empty button, silently, with no
        /// build error and no binding warning. The same trap caught the pull requests tab.
        /// </summary>
        public string StageLabel => Text["lgStage"];

        public string UnstageLabel => Text["lgUnstage"];

        [RelayCommand]
        private Task Stage() => owner.StageAsync(Change);

        [RelayCommand]
        private Task Unstage() => owner.UnstageAsync(Change);

        public void Retranslate()
        {
            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(StageLabel));
            OnPropertyChanged(nameof(UnstageLabel));
        }
    }

    /// <summary>One commit in the history list.</summary>
    public sealed partial class CommitRow(GitCommit commit) : ObservableObject
    {
        public GitCommit Commit { get; } = commit;

        private static Strings Text => Localization.Strings;

        public string When
        {
            get
            {
                if (Commit.When == DateTimeOffset.MinValue) return "";

                var age = DateTimeOffset.UtcNow - Commit.When;
                return age switch
                {
                    { TotalDays: >= 1 } => Text.Format("lgAgeDays", (int)age.TotalDays),
                    { TotalHours: >= 1 } => Text.Format("lgAgeHours", (int)age.TotalHours),
                    { TotalMinutes: >= 1 } => Text.Format("lgAgeMinutes", (int)age.TotalMinutes),
                    _ => Text["lgAgeJustNow"],
                };
            }
        }

        public string Exact => Commit.When == DateTimeOffset.MinValue
            ? ""
            : Commit.When.ToLocalTime().ToString("ddd dd MMM yyyy HH:mm");

        public void Retranslate()
        {
            OnPropertyChanged(nameof(When));
            OnPropertyChanged(nameof(Exact));
        }
    }
}
