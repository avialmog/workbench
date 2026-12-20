using System;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Workbench.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly Session session = new();
    private readonly DispatcherTimer clock;
    private DateTimeOffset lastRefresh = DateTimeOffset.MinValue;

    public MainViewModel()
    {
        WorkItems = new WorkItemsViewModel(session);
        PullRequests = new PullRequestsViewModel(session);
        LocalGit = new LocalGitViewModel(session);
        Pipelines = new PipelinesViewModel(session);
        Settings = new SettingsViewModel(session);

        session.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(ConnectionLabel));
            OnPropertyChanged(nameof(IsConnected));
            WorkItems.OnSessionChanged();
            PullRequests.OnSessionChanged();
            LocalGit.OnSessionChanged();
            Pipelines.OnSessionChanged();
            lastRefresh = DateTimeOffset.UtcNow;
        };

        // One timer for the whole window. It ticks every second so the elapsed time of a running
        // build moves, and reaches the server only once the refresh interval has passed - two
        // jobs that look like they need two timers and do not.
        clock = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, OnTick);
        clock.Start();

        // Nothing configured yet: open on Settings rather than on two empty lists.
        SelectedTab = session.Restore() ? 0 : SettingsTab;
    }

    public WorkItemsViewModel WorkItems { get; }
    public PullRequestsViewModel PullRequests { get; }
    public LocalGitViewModel LocalGit { get; }
    public PipelinesViewModel Pipelines { get; }
    public SettingsViewModel Settings { get; }

    [ObservableProperty] public partial int SelectedTab { get; set; }
    [ObservableProperty] public partial bool AutoRefresh { get; set; } = true;
    [ObservableProperty] public partial string LastRefreshLabel { get; set; } = "never";

    // Rebuilt rather than stored, so the list re-reads when the language changes. A ComboBox
    // bound to a fixed array would keep the old language's words until the window was reopened.
    public string[] IntervalNames =>
        [Text["interval30s"], Text["interval1m"], Text["interval5m"], Text["interval15m"]];

    private static readonly int[] IntervalSeconds = [30, 60, 300, 900];

    [ObservableProperty] public partial int IntervalIndex { get; set; } = 1;

    public bool IsConnected => session.HasWorkItems || session.HasPipelines;

    /// <summary>
    /// Right to left in Hebrew. Set on the window, so it reaches every panel inside it: the
    /// sidebars move to the right, the columns reverse, and the scroll bar changes sides.
    /// </summary>
    public FlowDirection FlowDirection => Localization.FlowDirection;

    [RelayCommand]
    private void ToggleLanguage() =>
        Localization.Use(Localization.Current == Language.Hebrew ? Language.English : Language.Hebrew);

    /// <summary>What the header says we are looking at - the work item tracker, since that is
    /// the one that can differ from the obvious answer.</summary>
    public string ConnectionLabel => session.WorkItemsLabel;

    private void OnTick(object? sender, EventArgs e)
    {
        // Durations first: this is the part that has to happen every second, and it touches
        // nothing outside the process.
        Pipelines.Tick();

        var since = DateTimeOffset.UtcNow - lastRefresh;
        LastRefreshLabel = lastRefresh == DateTimeOffset.MinValue
            ? Text["headerNever"]
            : since.TotalSeconds < 60
                ? Text.Format("headerSecondsAgo", (int)since.TotalSeconds)
                : Text.Format("headerMinutesAgo", (int)since.TotalMinutes);

        if (!AutoRefresh || !session.HasPipelines) return;
        if (since.TotalSeconds < IntervalSeconds[Clamp(IntervalIndex, IntervalSeconds.Length)]) return;

        // The pipeline runs and the pull requests refresh on the timer; the work items do not,
        // and neither does the local repository. The line between them is the cost of asking.
        // A pull request list is one request with the filtering done server-side, and a review
        // queue that only updates when you remember to press a button is a review queue you find
        // out about late. A work item query is two round trips plus a WIQL evaluation against a
        // shared server, for rows that change on human time scales. The local repository is left
        // out for a different reason: it is read by starting processes on this machine, and a
        // tab that runs git every thirty seconds whether or not anyone is looking at it is a
        // tab that fights the person's own shell for the index lock.
        _ = RefreshAsync(includeWorkItems: false);
    }

    [RelayCommand]
    private Task RefreshAll() => RefreshAsync(includeWorkItems: true);

    private async Task RefreshAsync(bool includeWorkItems)
    {
        lastRefresh = DateTimeOffset.UtcNow;

        var reloading = includeWorkItems
            ? new[] { Pipelines.LoadAsync(), PullRequests.LoadAsync(), WorkItems.LoadAsync() }
            : [Pipelines.LoadAsync(), PullRequests.LoadAsync()];

        await Task.WhenAll(reloading);
    }

    /// <summary>
    /// Settings is the last tab. Named rather than written as a bare number in two places,
    /// because the startup choice and any later jump have to agree about which tab that is - and
    /// because inserting a tab before it, which is what adding the pull requests and then the
    /// local repositories did, moves it each time.
    /// </summary>
    private const int SettingsTab = 4;

    /// <summary>
    /// Replacing a ComboBox's ItemsSource resets its selection, and the reset is written back
    /// through the binding - so the index this program holds becomes -1 the moment the interval
    /// list is re-read in the new language. The box then shows nothing and the next array lookup
    /// is out of range. The index is therefore put back after the list is raised, and every
    /// lookup clamps, because a selection of -1 is reachable and should not crash a window.
    /// </summary>
    private static int Clamp(int index, int length) => Math.Clamp(index, 0, length - 1);

    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        OnPropertyChanged(nameof(FlowDirection));
        OnPropertyChanged(nameof(ConnectionLabel));

        var interval = IntervalIndex;
        OnPropertyChanged(nameof(IntervalNames));
        IntervalIndex = Clamp(interval, IntervalNames.Length);

        // The refresh label was written in the old language and sits in a field; the next tick
        // would rewrite it, but a second of stale text on a visibly reloading window is the kind
        // of thing people notice and do not report.
        OnTick(this, EventArgs.Empty);
    }
}
