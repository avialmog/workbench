using System;
using System.Threading.Tasks;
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
        Pipelines = new PipelinesViewModel(session);
        Settings = new SettingsViewModel(session);

        session.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(ConnectionLabel));
            OnPropertyChanged(nameof(IsConnected));
            WorkItems.OnSessionChanged();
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
    public PipelinesViewModel Pipelines { get; }
    public SettingsViewModel Settings { get; }

    [ObservableProperty] public partial int SelectedTab { get; set; }
    [ObservableProperty] public partial bool AutoRefresh { get; set; } = true;
    [ObservableProperty] public partial string LastRefreshLabel { get; set; } = "never";

    public string[] IntervalNames { get; } = ["30 seconds", "1 minute", "5 minutes", "15 minutes"];
    private static readonly int[] IntervalSeconds = [30, 60, 300, 900];

    [ObservableProperty] public partial int IntervalIndex { get; set; } = 1;

    public bool IsConnected => session.HasWorkItems || session.HasPipelines;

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
            ? "never"
            : since.TotalSeconds < 60
                ? $"{(int)since.TotalSeconds}s ago"
                : $"{(int)since.TotalMinutes}m ago";

        if (!AutoRefresh || !session.HasPipelines) return;
        if (since.TotalSeconds < IntervalSeconds[IntervalIndex]) return;

        // Only the pipelines list refreshes on the timer. Work items change on human time scales,
        // and a query against them is two round trips plus a WIQL evaluation - not something to
        // do to a shared server every thirty seconds unasked.
        _ = RefreshAsync(pipelinesOnly: true);
    }

    [RelayCommand]
    private Task RefreshAll() => RefreshAsync(pipelinesOnly: false);

    private async Task RefreshAsync(bool pipelinesOnly)
    {
        lastRefresh = DateTimeOffset.UtcNow;
        if (pipelinesOnly)
            await Pipelines.LoadAsync();
        else
            await Task.WhenAll(Pipelines.LoadAsync(), WorkItems.LoadAsync());
    }

    /// <summary>
    /// Settings is tab 2. Named rather than written as a bare 2 in two places, because the
    /// startup choice and any later jump have to agree about which tab that is.
    /// </summary>
    private const int SettingsTab = 2;
}
