using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using QueryLens.Desktop.Services;
using QueryLens.History;

namespace QueryLens.Desktop.ViewModels;

/// <summary>
/// The window itself: which page is open, the refresh timer and disconnecting. Each page has its own view model.
/// </summary>
public partial class MainWindowViewModel : ObservableObject
{
    private const int OverviewPage = 0, ActivityPage = 1, QueriesPage = 2, SettingsPage = 4;
    private readonly PageViewModel[] _pages;
    private Task _pollTask = Task.CompletedTask;
    private Task _recordTask = Task.CompletedTask;

    [ObservableProperty] private int _pageIndex;
    [ObservableProperty] private string _connectionLabel = "Not connected";

    public MainWindowViewModel(IDiagnosticsSessionFactory factory, ILogger logger, SettingsStore? settings = null,
        HistoryStore? historyStore = null, ConnectionStore? connectionStore = null, BaselineStore? baselineStore = null)
    {
        Workspace = new Workspace(logger, settings ?? new SettingsStore(), historyStore);
        Connection = new(Workspace, factory, connectionStore) { Connected = OpenedAsync };
        Overview = new(Workspace);
        Activity = new(Workspace);
        Queries = new(Workspace, baselineStore ?? new BaselineStore());
        Storage = new(Workspace);
        Settings = new(Workspace, DeleteHistory);
        Queries.NPlusOne.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NPlusOneViewModel.IsTracing)) OnPropertyChanged(nameof(SidebarNote));
        };
        _pages = [Overview, Activity, Queries, Storage, Settings];
        _pages[PageIndex].Enter();

        Overview.OpenSession = id => { PageIndex = ActivityPage; Activity.Select(id); };
        Overview.OpenQueries = tab => { Queries.ShowLastHour(tab); PageIndex = QueriesPage; };
        Overview.OpenPeriod = (from, to) => { Queries.ShowPeriod(from, to); PageIndex = QueriesPage; };

        Workspace.SettingsChanged += OnSettingsChanged;
        Workspace.PropertyChanged += (_, e) => OnWorkspaceChanged(e.PropertyName);
        foreach (var page in _pages.Concat([Queries.Deadlocks, Queries.Compare]))
            page.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(PageViewModel.Description) or nameof(PageViewModel.IsOnDemand) or nameof(PageViewModel.CanRefresh))
                    UpdatePage();
            };
    }

    public Workspace Workspace { get; }
    public ConnectionViewModel Connection { get; }
    public OverviewViewModel Overview { get; }
    public ActivityViewModel Activity { get; }
    public QueriesViewModel Queries { get; }
    public StorageViewModel Storage { get; }
    public SettingsViewModel Settings { get; }

    public string[] Pages { get; } = ["Overview", "Activity", "Queries", "Storage & indexes", "Settings"];
    private PageViewModel Page => _pages[Math.Clamp(PageIndex, 0, _pages.Length - 1)];
    public string PageDescription => Page.Description;
    public bool ShowConnection => !Workspace.IsConnected;
    public bool ShowOverview => PageIndex == OverviewPage;
    public bool ShowActivity => PageIndex == ActivityPage;
    public bool ShowWorkload => PageIndex == QueriesPage;
    public bool ShowStorage => PageIndex == 3;
    public bool ShowSettings => PageIndex == SettingsPage;
    public bool HasError => Workspace.ErrorMessage.Length > 0;
    public bool HasNotice => Workspace.Notice.Length > 0;
    public string ReconnectLabel => Workspace.IsReconnecting ? "Reconnecting…" : "Reconnect";
    public string PauseLabel => Workspace.AutoRefresh ? "❚❚ Pause" : "▶ Resume";
    public string MonitoringLabel => PageIndex == SettingsPage ? "SETTINGS" : Page.IsOnDemand ? "ON DEMAND"
        : Workspace.IsLost ? "CONNECTION LOST"
        : Workspace.IsStale ? "PAUSED · LAST GOOD DATA" : Workspace.AutoRefresh ? "AUTO REFRESH" : "PAUSED";
    public string SampleStatus => Page.IsOnDemand ? "" : Workspace.SampleStatus;
    public string SidebarNote => (Queries.NPlusOne.IsTracing ? "N+1 trace running · " : "")
        + (Workspace.Settings.MaskSql ? "SQL values: masked" : "SQL values: shown");

    [RelayCommand]
    private void ToggleRefresh() => Workspace.AutoRefresh = !Workspace.AutoRefresh;

    private bool CanPressRefresh() => !Workspace.IsBusy && Page.CanRefresh;

    [RelayCommand(CanExecute = nameof(CanPressRefresh))]
    private Task RefreshAsync() => Page.RefreshAsync(true);

    partial void OnPageIndexChanged(int value)
    {
        foreach (var page in _pages) page.Leave();
        Workspace.SampleStatus = "";
        Raise(nameof(ShowOverview), nameof(ShowActivity), nameof(ShowWorkload), nameof(ShowStorage), nameof(ShowSettings));
        Page.Enter();
        UpdatePage();
    }

    private async Task OpenedAsync(DiagnosticsConnection connection, ConnectionOverview overview)
    {
        var server = Workspace.ServerKey(Connection.Host, Connection.Port);
        ConnectionLabel = $"{Connection.Host}:{Connection.Port} / {Connection.Database}";
        Overview.Describe(overview);
        Queries.Connected(Connection.Database);
        Workspace.Open(connection, overview, server);
        Queries.NPlusOne.Connected(Connection.Database);
        var token = Workspace.Lifetime;
        _pollTask = PollAsync(token);
        if (Workspace.History is { } history && overview.CanMonitor)
            _recordTask = new HistoryRecorder(connection.Session, history, server, () => Workspace.Settings.RecordHistory, Workspace.Logger).RunAsync(token);
        if (PageIndex == OverviewPage) Page.Enter();
        else PageIndex = OverviewPage;
        await Workspace.RefreshLiveAsync(false);
    }

    private async Task PollAsync(CancellationToken token)
    {
        try
        {
            var waited = 0;
            var sinceTick = 0;
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token);
                Workspace.CheckConnection();
                if (Workspace.IsLost) continue;
                // A range that ends now keeps moving, so re-read it now and then.
                if (++sinceTick >= 30)
                {
                    sinceTick = 0;
                    if (Workspace.AutoRefresh) Page.Tick();
                }
                if (++waited < Workspace.Settings.RefreshSeconds) continue;
                waited = 0;
                if (Workspace.AutoRefresh && !Workspace.IsBusy && !Page.IsOnDemand) await Page.RefreshAsync(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private bool CanReconnect() => Workspace.IsLost && !Workspace.IsReconnecting && !Workspace.IsDisconnecting;

    [RelayCommand(CanExecute = nameof(CanReconnect))]
    private async Task ReconnectAsync()
    {
        if (!await Workspace.ReconnectAsync()) return;
        await Workspace.RefreshLiveAsync(true);
        Page.Enter();
    }

    private bool CanDisconnect() => Workspace.IsConnected && !Workspace.IsDisconnecting;

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private async Task DisconnectAsync()
    {
        Workspace.IsDisconnecting = true;
        try
        {
            // While the connection is still usable, so the trace can be removed from the server.
            await Queries.NPlusOne.StopAsync();
            Workspace.Cancel();
            await Task.WhenAll(_pollTask, _recordTask);
            await Workspace.CloseAsync();
        }
        finally
        {
            Workspace.Reset();
            foreach (var page in _pages) page.Clear();
            Queries.NPlusOne.Forget();
            Connection.UpdateLastRecorded();
            // Put the saved details back, so reconnecting is one press.
            Connection.LoadConnections();
            Workspace.IsDisconnecting = false;
        }
    }

    public async Task ShutdownAsync()
    {
        Workspace.IsClosing = true;
        Connection.ConnectCommand.Cancel();
        Workspace.Cancel();
        if (Connection.ConnectCommand.ExecutionTask is { } connecting) await connecting;
        if (DisconnectCommand.ExecutionTask is { IsCompleted: false } disconnecting) await disconnecting;
        else if (Workspace.IsConnected) await DisconnectAsync();
    }

    private void DeleteHistory()
    {
        try
        {
            Workspace.History?.Clear();
            Queries.NPlusOne.Forget();
            Queries.Clear();
            Overview.ClearHistory();
            Connection.UpdateLastRecorded();
            Workspace.Notice = "Saved history deleted." + (Workspace.Settings.RecordHistory && Workspace.IsConnected ? " Recording continues; turn it off to stop." : "");
        }
        catch (Exception e)
        {
            Workspace.Logger.LogError(e, "Deleting history failed");
            Workspace.Notice = "The saved history could not be deleted.";
        }
    }

    private void OnSettingsChanged(AppSettings previous)
    {
        var next = Workspace.Settings;
        // What was kept under the old masking choice can't be changed to the new one.
        if (next.MaskSql != previous.MaskSql) Queries.NPlusOne.Forget();
        // The refresh interval, recording, the attention limits and the pattern limits leave the data on screen valid.
        var discard = next with
        {
            RefreshSeconds = previous.RefreshSeconds, RecordHistory = previous.RecordHistory, BlockedSeconds = previous.BlockedSeconds,
            TransactionMinutes = previous.TransactionMinutes, RunningSeconds = previous.RunningSeconds,
            ChattyPerMinute = previous.ChattyPerMinute, ChattyMilliseconds = previous.ChattyMilliseconds,
            DetectNPlusOne = previous.DetectNPlusOne
        } != previous;
        if (discard)
        {
            Workspace.Discard();
            foreach (var page in _pages) page.Clear();
        }
        else Overview.BuildAttention();
        Settings.Changed();
        Queries.NPlusOne.Sync();
        OnPropertyChanged(nameof(SidebarNote));
        Page.Enter();
    }

    private void OnWorkspaceChanged(string? name)
    {
        switch (name)
        {
            case nameof(Workspace.IsConnected):
                OnPropertyChanged(nameof(ShowConnection));
                Connection.UpdateCommands();
                DisconnectCommand.NotifyCanExecuteChanged();
                break;
            case nameof(Workspace.IsDisconnecting) or nameof(Workspace.IsLost) or nameof(Workspace.IsReconnecting):
                DisconnectCommand.NotifyCanExecuteChanged();
                ReconnectCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(ReconnectLabel));
                break;
            case nameof(Workspace.ErrorMessage): OnPropertyChanged(nameof(HasError)); return;
            case nameof(Workspace.Notice): OnPropertyChanged(nameof(HasNotice)); return;
            case nameof(Workspace.AutoRefresh): OnPropertyChanged(nameof(PauseLabel)); break;
            case nameof(Workspace.IsBusy): Activity.Busy(); Queries.Busy(); Storage.Busy(); Queries.Compare.UpdateBaseline(); break;
        }
        UpdatePage();
    }

    private void UpdatePage()
    {
        Raise(nameof(PageDescription), nameof(MonitoringLabel), nameof(SampleStatus));
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private void Raise(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }
}
