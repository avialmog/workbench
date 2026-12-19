using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Workbench.Core;

namespace Workbench.App.ViewModels;

public partial class PullRequestsViewModel(Session session) : ViewModelBase
{
    private CancellationTokenSource? inFlight;

    /// <summary>
    /// Who the token belongs to, as the id the search criteria take. Resolved once on the first
    /// load and kept, because two of the three scopes are meaningless without it.
    /// </summary>
    private string identityId = "";

    public ObservableCollection<PullRequestRow> PullRequests { get; } = [];

    /// <summary>
    /// The repository filter, with "every repository" as its first entry rather than as a
    /// separate checkbox - the API takes one repository id or none, so this is genuinely a choice
    /// of one from a list and not a set of independent switches like the pipeline filter.
    /// </summary>
    public ObservableCollection<RepositoryChoice> Repositories { get; } =
        [RepositoryChoice.Everything];

    [ObservableProperty] public partial PullRequestRow? Selected { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string Status { get; set; } =
        Localization.Strings["prStatusNotConnected"];

    // ---- filters ------------------------------------------------------------------------------

    // Rebuilt rather than stored so the lists re-read when the language changes, and in the same
    // order as the enums they index, which is what makes the cast below honest.
    public string[] ScopeNames =>
        [Text["prScopeReview"], Text["prScopeMine"], Text["prScopeEveryone"]];

    public string[] StatusNames =>
        [Text["prFilterActive"], Text["prFilterCompleted"], Text["prFilterAbandoned"], Text["prFilterAll"]];

    [ObservableProperty] public partial int ScopeIndex { get; set; }
    [ObservableProperty] public partial int StatusIndex { get; set; }
    [ObservableProperty] public partial int RepositoryIndex { get; set; }

    public int[] Counts { get; } = [25, 50, 100, 200];

    [ObservableProperty] public partial int CountIndex { get; set; } = 1;

    /// <summary>
    /// How many of these are waiting for this person to vote. Shown in the tab header, because
    /// it is the one figure worth seeing without switching to the tab - and it is counted from
    /// the rows already loaded rather than by asking the server a second question.
    ///
    /// Which means it counts what is on screen: with the scope set to everyone's pull requests it
    /// is the number among those that want your vote, not a project-wide total. That is the
    /// honest reading of a badge computed from a list, and the alternative - a second request on
    /// every refresh, with its own paging and its own failure - buys a number nobody asked for.
    /// </summary>
    [ObservableProperty] public partial int WaitingOnYouCount { get; set; }

    public bool HasWaitingOnYou => WaitingOnYouCount > 0;

    partial void OnWaitingOnYouCountChanged(int value) => OnPropertyChanged(nameof(HasWaitingOnYou));

    /// <summary>
    /// Clamped, because replacing a ComboBox's items resets its selection to -1 and writes that
    /// back here. The length check is not idle either: Math.Clamp throws when its minimum exceeds
    /// its maximum, so an empty list - which the repository list briefly is while it is being
    /// rebuilt - would take the window down rather than clamp to nothing.
    /// </summary>
    private static int Clamp(int index, int length) =>
        length <= 0 ? 0 : Math.Clamp(index, 0, length - 1);

    public PullRequestQuery Query => new()
    {
        Scope = (PullRequestScope)Clamp(ScopeIndex, ScopeNames.Length),
        Status = (PullRequestStatusFilter)Clamp(StatusIndex, StatusNames.Length),
        RepositoryId = Repositories.Count == 0
            ? ""
            : Repositories[Clamp(RepositoryIndex, Repositories.Count)].Id,
        IdentityId = identityId,
    };

    /// <summary>
    /// The request as it goes on the wire, shown under the filters. The same promise the work
    /// item list makes about its WIQL: nothing here is a black box.
    /// </summary>
    public string QueryText => Query.Describe(Counts[Clamp(CountIndex, Counts.Length)]);

    partial void OnScopeIndexChanged(int value) => Reload();
    partial void OnStatusIndexChanged(int value) => Reload();
    partial void OnRepositoryIndexChanged(int value) => Reload();
    partial void OnCountIndexChanged(int value) => Reload();

    /// <summary>
    /// Any filter change re-runs the query; the server does the filtering, so there is nothing to
    /// filter here and no stale local copy to keep in step. <see cref="quiet"/> is for the
    /// moments when several filters move at once - clearing them, or re-reading them in a new
    /// language - where one request should follow rather than one per property.
    /// </summary>
    private void Reload()
    {
        if (quiet) return;
        OnPropertyChanged(nameof(QueryText));
        if (session.HasGit) _ = LoadAsync();
    }

    // ---- loading ------------------------------------------------------------------------------

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (session.Git is not { } client)
        {
            // Said plainly: reading work items from Jira and leaving Azure DevOps unconfigured is
            // a perfectly reasonable thing to have done, and this tab is not a fault in it.
            Status = Text["prStatusNotConnected"];
            PullRequests.Clear();
            WaitingOnYouCount = 0;
            return;
        }

        var previous = inFlight;
        inFlight = new CancellationTokenSource();
        var token = inFlight.Token;
        previous?.Cancel();
        previous?.Dispose();

        IsBusy = true;
        Error = null;
        try
        {
            if (identityId.Length == 0)
            {
                identityId = await client.MyIdentityIdAsync(token);
                OnPropertyChanged(nameof(QueryText));
            }

            if (Repositories.Count == 1) await LoadRepositoriesAsync(client, token);
            if (token.IsCancellationRequested) return;

            var query = Query;
            if (!query.IsReadyToSend)
            {
                // Two of the three scopes are about a person, and the server was asked who this
                // token belongs to and did not say. Sending the query anyway would drop the
                // identity criterion and answer with the whole project's pull requests - a list
                // that looks entirely plausible and is the wrong answer.
                Status = Text["prStatusNoIdentity"];
                PullRequests.Clear();
                WaitingOnYouCount = 0;
                return;
            }

            var found = await client.GetPullRequestsAsync(
                query, Counts[Clamp(CountIndex, Counts.Length)], token);
            if (token.IsCancellationRequested) return;

            // Restored by pull request id rather than by row, because every row object is new
            // after a refresh and a list that loses the selected row on every auto-refresh
            // cannot be read.
            var selectedId = Selected?.PullRequest.Id;

            PullRequests.Clear();
            foreach (var pr in found) PullRequests.Add(new PullRequestRow(pr, identityId));

            if (selectedId is { } id)
                Selected = PullRequests.FirstOrDefault(row => row.PullRequest.Id == id);

            WaitingOnYouCount = found.Count(pr => pr.AwaitsVoteFrom(identityId));

            Status = found.Count == 0
                ? Text["prStatusNone"]
                : Text.Format("prStatusSummary", found.Count, WaitingOnYouCount);
        }
        catch (OperationCanceledException)
        {
        }
        catch (TrackerException error)
        {
            // Shown verbatim. A token made before this tab existed has no Code scope, and Azure
            // DevOps says exactly that - which is more use than any sentence of this program's.
            Error = error.Message;
            Status = Text["prStatusFailed"];
        }
        finally
        {
            if (!token.IsCancellationRequested) IsBusy = false;
        }
    }

    private async Task LoadRepositoriesAsync(AzureDevOpsClient client, CancellationToken token)
    {
        try
        {
            foreach (var repository in await client.ListRepositoriesAsync(token))
                Repositories.Add(new RepositoryChoice(repository.Id, repository.Name));
        }
        catch (TrackerException)
        {
            // Same reasoning as the work item types and the pipeline definitions: with no list,
            // the filter stays on "every repository" and the pull requests are unaffected. A
            // project where the repository list is forbidden but the pull requests are not is
            // unlikely, but it is not worth an empty tab if it happens.
        }
    }

    [RelayCommand]
    private void OpenInBrowser()
    {
        if (Selected is { } row && session.Git is { } client)
            Browser.Open(client.Connection.PullRequestPage(
                row.PullRequest.RepositoryName, row.PullRequest.Id));
    }

    [RelayCommand]
    private void ClearFilters()
    {
        // Set quietly and reloaded once, rather than letting each property's change handler fire
        // its own request.
        quiet = true;
        try
        {
            ScopeIndex = 0;
            StatusIndex = 0;
            RepositoryIndex = 0;
        }
        finally
        {
            quiet = false;
        }

        Reload();
    }

    private bool quiet;

    public void OnSessionChanged()
    {
        PullRequests.Clear();
        WaitingOnYouCount = 0;

        // The identity belongs to the token, and the token may well have just changed.
        identityId = "";

        // Clearing an ObservableCollection raises a reset, and a ComboBox answers a reset by
        // setting its selection to -1 and writing that back through the binding. Quiet, or
        // reconnecting fires a request for the -1, another for the 0 put back, and a third below.
        quiet = true;
        try
        {
            Repositories.Clear();
            Repositories.Add(RepositoryChoice.Everything);
            RepositoryIndex = 0;
        }
        finally
        {
            quiet = false;
        }

        Status = Text[session.HasGit ? "prStatusLoading" : "prStatusNotConnected"];
        if (session.HasGit) _ = LoadAsync();
    }

    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        if (!session.HasGit) Status = Text["prStatusNotConnected"];

        // Each combo box is re-read in the new language, and replacing a ComboBox's items resets
        // its selection to -1 and writes that back through the binding - so each index is saved
        // and put back, exactly as the interval list in the header has to be.
        var scope = ScopeIndex;
        var state = StatusIndex;
        quiet = true;
        try
        {
            OnPropertyChanged(nameof(ScopeNames));
            OnPropertyChanged(nameof(StatusNames));
            ScopeIndex = Clamp(scope, ScopeNames.Length);
            StatusIndex = Clamp(state, StatusNames.Length);
        }
        finally
        {
            quiet = false;
        }

        // "Every repository" is the one entry here whose name is a word rather than a repository's
        // own, so it is the one that has to be re-read.
        foreach (var choice in Repositories) choice.Retranslate();

        foreach (var row in PullRequests) row.Retranslate();
        OnPropertyChanged(nameof(QueryText));
    }

    /// <summary>
    /// One repository in the filter box, or the "every repository" entry that stands at the top
    /// of it. That entry's name is a translated word rather than a repository's own, which is why
    /// this can be told to re-read it.
    /// </summary>
    public sealed partial class RepositoryChoice : ObservableObject
    {
        private readonly string? key;
        private readonly string name;

        public RepositoryChoice(string id, string name)
        {
            Id = id;
            this.name = name;
        }

        private RepositoryChoice(string key)
        {
            Id = "";
            name = "";
            this.key = key;
        }

        public static RepositoryChoice Everything => new("prEveryRepository");

        public string Id { get; }

        public string Name => key is null ? name : Localization.Strings[key];

        public void Retranslate() => OnPropertyChanged(nameof(Name));
    }

    /// <summary>
    /// A pull request as the list shows it.
    ///
    /// The wrapper carries the one thing the record cannot: who is looking. Whether a row is
    /// waiting on <em>you</em> depends on the identity the token belongs to, and that is not a
    /// property of the pull request.
    /// </summary>
    public sealed partial class PullRequestRow(PullRequest pullRequest, string identityId)
        : ObservableObject
    {
        public PullRequest PullRequest { get; } = pullRequest;

        private static Strings Text => Localization.Strings;

        /// <summary>Whether this one is waiting for the person reading the list.</summary>
        public bool AwaitsYou => PullRequest.AwaitsVoteFrom(identityId);

        /// <summary>
        /// The badge on a row that wants your vote. A property on the row rather than
        /// <c>{app:Tr}</c> in the markup, because that extension binds to the data context's
        /// <c>Text</c> property - which inside a row template is this row, not the view model.
        /// Written as markup it renders nothing at all, silently.
        /// </summary>
        public string YourVoteLabel => Text["prYourVote"];

        /// <summary>
        /// What the row is saying, reduced to one value for the glyph's colour.
        ///
        /// The order is a priority and not a set: a pull request can be a draft with a conflict
        /// and two approvals all at once, and exactly one of those gets the colour. Closed first,
        /// because nothing else matters about a completed pull request; then draft, because a
        /// draft is not asking for anything yet and its conflicts are its author's business.
        /// </summary>
        public PullRequestSignal Signal => PullRequest.State switch
        {
            PullRequestState.Completed or PullRequestState.Abandoned => PullRequestSignal.Closed,
            _ when PullRequest.IsDraft => PullRequestSignal.Draft,
            _ when PullRequest.IsRejected || PullRequest.HasConflicts => PullRequestSignal.Blocked,
            _ when PullRequest.IsWaitingForAuthor => PullRequestSignal.WaitingForAuthor,
            _ when PullRequest.Reviewers.Count > 0 && PullRequest.Approvals == PullRequest.Reviewers.Count
                => PullRequestSignal.Approved,
            _ => PullRequestSignal.Open,
        };

        public string Glyph => Signal switch
        {
            PullRequestSignal.Approved => "✓",
            PullRequestSignal.WaitingForAuthor => "⚠",
            PullRequestSignal.Blocked => "✕",
            PullRequestSignal.Draft => "✎",
            PullRequestSignal.Closed => "⌀",
            _ => "○",
        };

        /// <summary>
        /// The same ladder in words. The glyph carries the colour and this carries the meaning,
        /// so neither depends on the other being readable.
        /// </summary>
        public string SignalText => PullRequest.State switch
        {
            PullRequestState.Completed => Text["prStateCompleted"],
            PullRequestState.Abandoned => Text["prStateAbandoned"],
            // A state this program does not recognise, shown in the server's own word rather
            // than given a translation nobody has seen before.
            PullRequestState.Unknown or PullRequestState.NotSet when PullRequest.RawStatus.Length > 0
                => Text.Format("prStateUnknown", PullRequest.RawStatus),
            _ when PullRequest.IsDraft => Text["prStateDraft"],
            _ when PullRequest.IsRejected => Text["prStateRejected"],
            _ when PullRequest.HasConflicts => Text["prStateConflicts"],
            _ when PullRequest.IsWaitingForAuthor => Text["prStateWaitingForAuthor"],
            _ when PullRequest.Reviewers.Count == 0 => Text["prStateNoReviewers"],
            _ => Text.Format("prStateApprovals", PullRequest.Approvals, PullRequest.Reviewers.Count),
        };

        /// <summary>
        /// How long it has been open. Coarse on purpose - a pull request's age is read in days
        /// and the minutes would be noise - which is also why this tab has no per-second tick
        /// like the pipelines tab: nothing here changes between two refreshes.
        /// </summary>
        public string Age => PullRequest.Age(DateTimeOffset.UtcNow) switch
        {
            null => "",
            { TotalDays: >= 1 } span => Text.Format("prAgeDays", (int)span.TotalDays),
            { TotalHours: >= 1 } span => Text.Format("prAgeHours", (int)span.TotalHours),
            var span => Text.Format("prAgeMinutes", (int)span!.Value.TotalMinutes),
        };

        public string Created => PullRequest.CreatedAt is { } at
            ? at.ToLocalTime().ToString("ddd HH:mm")
            : "";

        /// <summary>The reviewers, for the tooltip - the votes the one-line summary folds away.</summary>
        public string ReviewerTip => PullRequest.Reviewers.Count == 0
            ? Text["prStateNoReviewers"]
            : string.Join("\n", PullRequest.Reviewers.Select(reviewer =>
                $"{reviewer.DisplayName} — {Verdict(reviewer)}{(reviewer.IsRequired ? Text["prRequiredSuffix"] : "")}"));

        private static string Verdict(PullRequestReviewer reviewer) => reviewer.Verdict switch
        {
            ReviewerVote.Approved => Text["prVoteApproved"],
            ReviewerVote.ApprovedWithSuggestions => Text["prVoteApprovedWithSuggestions"],
            ReviewerVote.WaitingForAuthor => Text["prVoteWaitingForAuthor"],
            ReviewerVote.Rejected => Text["prVoteRejected"],
            _ => Text["prVoteNone"],
        };

        public void Retranslate()
        {
            OnPropertyChanged(nameof(SignalText));
            OnPropertyChanged(nameof(Age));
            OnPropertyChanged(nameof(ReviewerTip));
            OnPropertyChanged(nameof(YourVoteLabel));
        }
    }
}
