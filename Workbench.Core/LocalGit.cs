using System.Globalization;

namespace Workbench.Core;

/// <summary>
/// What git says has happened to one path, in the two places it tracks separately.
/// </summary>
public enum FileState
{
    Unmodified,
    Modified,
    Added,
    Deleted,
    Renamed,
    Copied,
    TypeChanged,
    Untracked,
    Ignored,
    Conflicted,

    /// <summary>A code this program has not seen. Shown as git's own letter rather than hidden.</summary>
    Unknown,
}

/// <summary>
/// One changed path.
///
/// The index and the working tree are kept as two fields rather than collapsed into one status,
/// because git tracks them separately and the difference is the whole reason the staging area
/// exists: a file can be staged as added and since deleted on disk, and a list that shows one
/// state per file has to pick which of those two truths to tell.
/// </summary>
public sealed record GitChange(string Path, FileState Index, FileState Worktree, string? RenamedFrom = null)
{
    public bool IsConflicted => Index == FileState.Conflicted || Worktree == FileState.Conflicted;

    public bool IsUntracked => Worktree == FileState.Untracked;

    public bool IsIgnored => Worktree == FileState.Ignored;

    /// <summary>Whether a commit right now would include this path.</summary>
    public bool IsStaged =>
        !IsConflicted && !IsUntracked && !IsIgnored && Index != FileState.Unmodified;

    /// <summary>Whether the file on disk differs from what is staged.</summary>
    public bool HasWorktreeChanges =>
        !IsConflicted && Worktree is not (FileState.Unmodified or FileState.Ignored);

    /// <summary>The path as a person reads it, naming both ends of a rename.</summary>
    public string Display => RenamedFrom is null ? Path : $"{RenamedFrom} → {Path}";
}

/// <summary>One commit, as the history list shows it.</summary>
public sealed record GitCommit(
    string Hash, string ShortHash, string Author, DateTimeOffset When, string Subject);

/// <summary>
/// One branch. Local branches and remote-tracking branches are the same record with a flag,
/// because the list a person wants to see is one list: the branches here, and the ones on the
/// server that are not here yet.
/// </summary>
public sealed record GitBranch(string Name, string? Upstream, bool IsCurrent, bool IsRemote = false)
{
    /// <summary>The short name a remote branch would have locally: origin/spike becomes spike.</summary>
    public string LocalName =>
        IsRemote && Name.IndexOf('/') is var slash and >= 0 ? Name[(slash + 1)..] : Name;
}

/// <summary>
/// Where a repository stands: the branch, its distance from its upstream, and every path git
/// reports as changed.
/// </summary>
public sealed record RepositoryStatus(
    string Root,
    string Branch,
    string Commit,
    string? Upstream,
    int Ahead,
    int Behind,
    IReadOnlyList<GitChange> Changes)
{
    /// <summary>What git writes for branch.head when HEAD is not on a branch.</summary>
    public const string Detached = "(detached)";

    /// <summary>What git writes for branch.oid before the first commit.</summary>
    public const string NoCommitYet = "(initial)";

    public bool IsDetached => Branch == Detached;

    public bool HasCommits => Commit != NoCommitYet;

    public bool HasUpstream => !string.IsNullOrEmpty(Upstream);

    public string ShortCommit => HasCommits && Commit.Length > 7 ? Commit[..7] : Commit;

    public IEnumerable<GitChange> Staged => Changes.Where(c => c.IsStaged);

    public IEnumerable<GitChange> Unstaged =>
        Changes.Where(c => c.HasWorktreeChanges && !c.IsUntracked);

    public IEnumerable<GitChange> Untracked => Changes.Where(c => c.IsUntracked);

    public IEnumerable<GitChange> Conflicted => Changes.Where(c => c.IsConflicted);

    public int StagedCount => Staged.Count();

    public int UnstagedCount => Unstaged.Count();

    public int UntrackedCount => Untracked.Count();

    public int ConflictCount => Conflicted.Count();

    /// <summary>Everything that is not committed, which is the number worth putting on a tab.</summary>
    public int PendingCount => Changes.Count(c => !c.IsIgnored);

    public bool IsClean => PendingCount == 0;

    /// <summary>
    /// Whether a commit would do anything. Git refuses an empty commit, and a button that
    /// produces "nothing added to commit" is a button that should have been disabled.
    /// </summary>
    public bool CanCommit => StagedCount > 0 && ConflictCount == 0;

    /// <summary>
    /// A branch with no upstream has nothing to be ahead of, and pushing it is exactly how it
    /// gets one - so "nothing to push" is wrong for that case and the button stays live.
    /// </summary>
    public bool CanPush => HasCommits && !IsDetached && (!HasUpstream || Ahead > 0);

    public bool CanPull => HasUpstream && Behind > 0;
}

/// <summary>
/// The local repository, read and written by running git.
///
/// Every command is built as a list of arguments rather than a command line, every path is
/// passed after <c>--</c>, and every listing is asked for in a machine format with NUL
/// separators. That combination is what makes a file called <c>--force</c>, or a branch with a
/// quote in its name, or a commit message containing a newline, merely data.
/// </summary>
public sealed class LocalGit(IGitRunner runner)
{
    /// <summary>The record separator asked of git log, so a multi-line body cannot split a row.</summary>
    private const char RecordEnd = '\x1e';

    private const char FieldEnd = '\x1f';

    /// <summary>
    /// Turns any path inside a repository into that repository's root, and fails if it is not in
    /// one. Asked of git rather than answered by looking for a <c>.git</c> directory, because
    /// that answer is wrong for a worktree, a submodule and a bare repository, and git already
    /// knows.
    /// </summary>
    public async Task<string> ResolveRootAsync(string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new GitException("Give the path of a folder inside a git repository.");

        if (!Directory.Exists(path))
            throw new GitException($"There is no folder at “{path}”.");

        var result = await runner.RunAsync(path, ["rev-parse", "--show-toplevel"], ct);
        if (!result.Ok) throw new GitException(result.Message, result.ExitCode);

        var root = result.Output.Trim();
        if (root.Length == 0) throw new GitException($"“{path}” is not inside a git repository.");

        // Git answers with forward slashes on Windows. Normalising here means the path saved in
        // the settings file is the one Windows would print, and two spellings of one repository
        // do not both end up in the list.
        return Path.GetFullPath(root);
    }

    public async Task<RepositoryStatus> StatusAsync(string root, CancellationToken ct = default)
    {
        var result = await runner.RunAsync(root,
            ["status", "--porcelain=v2", "--branch", "--untracked-files=normal", "-z"], ct);

        if (!result.Ok) throw new GitException(result.Message, result.ExitCode);

        return ReadStatus(root, result.Output);
    }

    public async Task<IReadOnlyList<GitCommit>> LogAsync(
        string root, int count, CancellationToken ct = default)
    {
        var result = await runner.RunAsync(root,
            [
                "log", $"--max-count={count}",
                $"--format=%H{FieldEnd}%h{FieldEnd}%an{FieldEnd}%aI{FieldEnd}%s{RecordEnd}",
            ], ct);

        // A repository with no commits yet is not a failure to report; it is a history of none.
        if (!result.Ok)
            return result.Error.Contains("does not have any commits", StringComparison.OrdinalIgnoreCase)
                ? []
                : throw new GitException(result.Message, result.ExitCode);

        return ReadLog(result.Output);
    }

    /// <summary>
    /// Every branch: the local ones and the remote-tracking ones, in one request.
    ///
    /// for-each-ref rather than <c>branch --list --all</c> because it can be told to report the
    /// full refname, which is the only reliable way to tell a local branch called
    /// <c>origin/thing</c> - which is legal - from a remote-tracking branch of that name.
    /// </summary>
    public async Task<IReadOnlyList<GitBranch>> BranchesAsync(string root, CancellationToken ct = default)
    {
        var result = await runner.RunAsync(root,
            [
                "for-each-ref",
                "--format=%(refname)\t%(refname:short)\t%(upstream:short)\t%(HEAD)\t%(symref)",
                "refs/heads", "refs/remotes",
            ], ct);

        if (!result.Ok) throw new GitException(result.Message, result.ExitCode);

        return ReadBranches(result.Output);
    }

    public Task<GitResult> StageAsync(string root, IEnumerable<string> paths, CancellationToken ct = default) =>
        PathCommand(root, ["add", "--"], paths, ct);

    /// <summary>
    /// Unstages, with reset rather than the newer restore.
    ///
    /// This was written the other way round first, on the reasoning that restore is the modern
    /// spelling and reset the legacy one. In a repository whose first commit has not been made
    /// it is restore that fails - "fatal: could not resolve HEAD", because --staged restores the
    /// index *from* HEAD and there is not one yet - while plain reset, which has no source to
    /// resolve when given a path, simply empties the entry. The test that runs real git is what
    /// said so; no amount of reading the two manual pages did.
    /// </summary>
    public Task<GitResult> UnstageAsync(string root, IEnumerable<string> paths, CancellationToken ct = default) =>
        PathCommand(root, ["reset", "-q", "--"], paths, ct);

    public Task<GitResult> CommitAsync(string root, string message, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(message))
            throw new GitException("A commit needs a message.");

        // -m takes the message as one argument, newlines and all, so nothing has to be escaped
        // and nothing is interpreted. --cleanup=strip is git's own default for -m, stated here
        // so that a message typed with trailing blank lines commits as the person sees it.
        return Run(root, ["commit", "--cleanup=strip", "-m", message], ct);
    }

    public Task<GitResult> FetchAsync(string root, CancellationToken ct = default) =>
        Run(root, ["fetch", "--prune"], ct);

    /// <summary>
    /// Fast-forward only, deliberately.
    ///
    /// A plain pull on diverged history starts a merge or a rebase, and if that stops on a
    /// conflict the person is left mid-operation by a button they pressed to catch up. --ff-only
    /// either moves the branch or refuses and explains, and refusing is a state anyone can get
    /// out of.
    /// </summary>
    public Task<GitResult> PullAsync(string root, CancellationToken ct = default) =>
        Run(root, ["pull", "--ff-only"], ct);

    public Task<GitResult> PushAsync(string root, RepositoryStatus status, CancellationToken ct = default) =>
        Run(root, PushArguments(status), ct);

    public Task<GitResult> SwitchAsync(string root, string branch, CancellationToken ct = default) =>
        // switch rather than checkout: it only ever changes branches, so a branch whose name
        // happens to match a file cannot turn this into a discard of that file's changes.
        Run(root, ["switch", "--", branch], ct);

    /// <summary>
    /// Starts a branch here and moves onto it. Any uncommitted work comes along, which is what
    /// git does and what someone who has started changing things before naming the branch wants.
    /// </summary>
    public async Task<GitResult> CreateBranchAsync(string root, string name, CancellationToken ct = default)
    {
        var wanted = await ValidBranchNameAsync(root, name, ct);
        return await Run(root, ["switch", "-c", wanted], ct);
    }

    /// <summary>
    /// Makes a local branch from one that only exists on the server, and switches to it.
    ///
    /// --track rather than letting git guess from the bare name: the guess is only made when
    /// exactly one remote has that branch, so on a repository with two remotes the same click
    /// would work on one machine and fail on another. Naming the remote-tracking ref says which.
    /// </summary>
    public Task<GitResult> TrackBranchAsync(string root, string remoteBranch, CancellationToken ct = default) =>
        Run(root, ["switch", "--track", remoteBranch], ct);

    /// <summary>
    /// Deletes a branch.
    ///
    /// <paramref name="force"/> is the difference between -d and -D, and it is the only
    /// irreversible thing this program can be asked to do. -d refuses a branch whose commits are
    /// not merged anywhere, which is git protecting work that would otherwise only be reachable
    /// by its hash; -D ignores that. So force is never a default, never a flag on the ordinary
    /// path, and is only reached after -d has already refused and said why.
    /// </summary>
    public Task<GitResult> DeleteBranchAsync(
        string root, string name, bool force = false, CancellationToken ct = default) =>
        Run(root, ["branch", force ? "-D" : "-d", "--", name], ct);

    public async Task<GitResult> RenameBranchAsync(
        string root, string from, string to, CancellationToken ct = default)
    {
        var wanted = await ValidBranchNameAsync(root, to, ct);
        return await Run(root, ["branch", "-m", "--", from, wanted], ct);
    }

    /// <summary>
    /// Asks git whether a name is a legal branch name, and returns git's normalised form of it.
    ///
    /// Asked rather than matched against a pattern here: the rules are longer than they look -
    /// no "..", no trailing ".lock", no control characters, no leading or trailing slash, and a
    /// handful more - and a pattern written from memory would reject names git accepts, which is
    /// worse than useless.
    ///
    /// The one check made first is a leading dash, because check-ref-format reads that as an
    /// option of its own and answers with its usage text rather than with an explanation.
    /// </summary>
    public async Task<string> ValidBranchNameAsync(string root, string name, CancellationToken ct = default)
    {
        var wanted = (name ?? "").Trim();

        if (wanted.Length == 0)
            throw new GitException("Give the branch a name.");

        if (wanted.StartsWith('-'))
            throw new GitException($"A branch name cannot begin with a dash: “{wanted}”.");

        var result = await runner.RunAsync(root, ["check-ref-format", "--branch", wanted], ct);
        if (!result.Ok) throw new GitException(result.Message, result.ExitCode);

        var normalised = result.Output.Trim();
        return normalised.Length == 0 ? wanted : normalised;
    }

    /// <summary>
    /// The push a given state needs. Separated out because the interesting part is the decision,
    /// not the running: a branch with no upstream has to say where it is going, and saying it
    /// wrongly is how a branch ends up pushed somewhere nobody looks.
    /// </summary>
    public static string[] PushArguments(RepositoryStatus status) => status.HasUpstream
        ? ["push"]
        : ["push", "--set-upstream", "origin", status.Branch];

    /// <summary>The command as a person would have typed it, for showing beside the button.</summary>
    public static string Describe(IEnumerable<string> arguments) =>
        "git " + string.Join(' ', arguments.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));

    private async Task<GitResult> Run(string root, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var result = await runner.RunAsync(root, arguments, ct);
        if (!result.Ok) throw new GitException(result.Message, result.ExitCode);
        return result;
    }

    private Task<GitResult> PathCommand(
        string root, string[] command, IEnumerable<string> paths, CancellationToken ct)
    {
        var arguments = new List<string>(command);
        arguments.AddRange(paths);

        // Nothing but the verb and its options: no paths means git would act on everything,
        // and "stage nothing" turning into "stage the entire tree" is not a mistake to make
        // with a button.
        if (arguments.Count == command.Length)
            throw new GitException("No files were chosen.");

        return Run(root, arguments, ct);
    }

    // ---- parsing ---------------------------------------------------------------------------

    /// <summary>
    /// Reads <c>status --porcelain=v2 --branch -z</c>.
    ///
    /// v2 rather than v1 because v1 cannot say how far ahead the branch is, and -z because
    /// without it git quotes any path that is not plain ASCII - so a Hebrew filename arrives as
    /// backslash escapes and is then handed back to git as a path that does not exist.
    /// </summary>
    internal static RepositoryStatus ReadStatus(string root, string output)
    {
        var branch = RepositoryStatus.Detached;
        var commit = RepositoryStatus.NoCommitYet;
        string? upstream = null;
        var ahead = 0;
        var behind = 0;
        var changes = new List<GitChange>();

        var records = output.Split('\0');
        for (var i = 0; i < records.Length; i++)
        {
            var record = records[i];
            if (record.Length == 0) continue;

            if (record.StartsWith("# ", StringComparison.Ordinal))
            {
                var header = record[2..];
                if (Take(header, "branch.head ") is { } head) branch = head;
                else if (Take(header, "branch.oid ") is { } oid) commit = oid;
                else if (Take(header, "branch.upstream ") is { } tracking) upstream = tracking;
                else if (Take(header, "branch.ab ") is { } distance) (ahead, behind) = ReadDistance(distance);
                continue;
            }

            switch (record[0])
            {
                case '1':
                    if (Split(record, 9) is { } ordinary)
                        changes.Add(new GitChange(ordinary[8], Code(ordinary[1], 0), Code(ordinary[1], 1)));
                    break;

                case '2':
                    // The original path is its own NUL-terminated field, immediately after this
                    // record - which is why this loop reads the array and not a line at a time.
                    if (Split(record, 10) is { } renamed)
                    {
                        var from = i + 1 < records.Length ? records[++i] : "";
                        changes.Add(new GitChange(
                            renamed[9], Code(renamed[1], 0), Code(renamed[1], 1), from));
                    }

                    break;

                case 'u':
                    if (Split(record, 11) is { } unmerged)
                        changes.Add(new GitChange(
                            unmerged[10], FileState.Conflicted, FileState.Conflicted));
                    break;

                case '?':
                    if (Split(record, 2) is { } untracked)
                        changes.Add(new GitChange(untracked[1], FileState.Unmodified, FileState.Untracked));
                    break;

                case '!':
                    if (Split(record, 2) is { } ignored)
                        changes.Add(new GitChange(ignored[1], FileState.Unmodified, FileState.Ignored));
                    break;
            }
        }

        return new RepositoryStatus(root, branch, commit, upstream, ahead, behind, changes);
    }

    internal static IReadOnlyList<GitCommit> ReadLog(string output)
    {
        var commits = new List<GitCommit>();

        foreach (var record in output.Split(RecordEnd))
        {
            // Git puts a newline between records, so each one after the first begins with it.
            var fields = record.Trim('\n', '\r').Split(FieldEnd);
            if (fields.Length < 5 || fields[0].Length == 0) continue;

            commits.Add(new GitCommit(
                fields[0],
                fields[1],
                fields[2],
                DateTimeOffset.TryParse(fields[3], CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var when)
                    ? when
                    : DateTimeOffset.MinValue,
                fields[4]));
        }

        return commits;
    }

    /// <summary>
    /// Reads for-each-ref: full refname, short name, upstream, HEAD marker, symref.
    /// </summary>
    internal static IReadOnlyList<GitBranch> ReadBranches(string output)
    {
        var branches = new List<GitBranch>();

        foreach (var line in output.Split('\n'))
        {
            var fields = line.Trim('\r').Split('\t');
            if (fields.Length < 5 || fields[0].Length == 0) continue;

            // origin/HEAD is a symbolic ref pointing at the remote's default branch. It is not a
            // branch anybody switches to, and listed as one it appears to be a duplicate of
            // whichever branch it points at.
            if (fields[4].Length > 0) continue;

            var remote = fields[0].StartsWith("refs/remotes/", StringComparison.Ordinal);

            branches.Add(new GitBranch(
                fields[1],
                fields[2].Length == 0 ? null : fields[2],
                fields[3] == "*",
                remote));
        }

        return branches;
    }

    /// <summary>
    /// <c>+2 -3</c>. Absent entirely when the branch has no upstream, so the caller's zeroes
    /// stand - which is right: a branch that tracks nothing is not behind anything.
    /// </summary>
    private static (int Ahead, int Behind) ReadDistance(string value)
    {
        var parts = value.Split(' ');
        if (parts.Length < 2) return (0, 0);

        return (Number(parts[0]), Number(parts[1]));

        static int Number(string signed) =>
            int.TryParse(signed.AsSpan(1), CultureInfo.InvariantCulture, out var n) ? Math.Abs(n) : 0;
    }

    private static string? Take(string header, string prefix) =>
        header.StartsWith(prefix, StringComparison.Ordinal) ? header[prefix.Length..] : null;

    /// <summary>
    /// Splits off exactly the fixed fields and leaves the rest as the path, because a path can
    /// contain spaces and is always last.
    /// </summary>
    private static string[]? Split(string record, int fields)
    {
        var parts = record.Split(' ', fields);
        return parts.Length == fields ? parts : null;
    }

    private static FileState Code(string xy, int position) =>
        position < xy.Length
            ? xy[position] switch
            {
                '.' => FileState.Unmodified,
                'M' => FileState.Modified,
                'A' => FileState.Added,
                'D' => FileState.Deleted,
                'R' => FileState.Renamed,
                'C' => FileState.Copied,
                'T' => FileState.TypeChanged,
                'U' => FileState.Conflicted,
                _ => FileState.Unknown,
            }
            : FileState.Unknown;
}
