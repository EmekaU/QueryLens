using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using QueryLens.Data.Models;
using QueryLens.Desktop.Services;
using QueryLens.History;

namespace QueryLens.Desktop.ViewModels;

/// <summary>Presentation state only. Services own connections, SQL, serialization and caching.</summary>
public partial class MainWindowViewModel(IDiagnosticsSessionFactory factory, ILogger logger, SettingsStore? settings = null, HistoryStore? historyStore = null,
    ConnectionStore? connectionStore = null) : ObservableObject
{
    private readonly SettingsStore _settings = settings ?? new SettingsStore();
    private int _settingsRevision;
    private DiagnosticsConnection? _connection;
    private CancellationTokenSource? _lifetime;
    private Task _pollTask = Task.CompletedTask;
    private Task _refreshTask = Task.CompletedTask;
    private Task _recordTask = Task.CompletedTask;
    private bool _closing;
    private ConnectionOverview? _overview;
    private LiveSnapshot? _live;
    private WorkloadSnapshot? _workload;
    private StorageSnapshot? _storage;

    public string[] Pages { get; } = ["Overview", "Activity", "Query workload", "Storage & indexes", "Settings"];
    public string[] HistoryRanges { get; } = ["Last hour", "Last 6 hours", "Last 24 hours", "Last 7 days", "Custom"];
    public string[] HistoryRankings { get; } = ["Total elapsed", "Total CPU", "Average elapsed", "Average CPU", "Executions", "Page reads", "Memory used"];
    private IReadOnlyList<QueryHistory> _historyRows = [];
    [ObservableProperty] private int _historyRangeIndex;
    [ObservableProperty] private int _historyRankingIndex;
    [ObservableProperty] private DateTime? _historyFromDate;
    [ObservableProperty] private TimeSpan? _historyFromTime;
    [ObservableProperty] private DateTime? _historyToDate;
    [ObservableProperty] private TimeSpan? _historyToTime;
    private bool _historyWanted;
    /// <summary>The latest Query Store read, so callers can wait for it.</summary>
    public Task HistoryLoad { get; private set; } = Task.CompletedTask;
    public bool IsCustomRange => HistoryRangeIndex == 4;

    partial void OnHistoryRangeIndexChanged(int value)
    {
        if (IsCustomRange && HistoryFromDate is null)
            (HistoryFromDate, HistoryFromTime, HistoryToDate, HistoryToTime) = LastHour();
        OnPropertyChanged(nameof(IsCustomRange));
        ReloadHistory();
    }
    partial void OnHistoryFromDateChanged(DateTime? value) => ReloadHistory();
    partial void OnHistoryFromTimeChanged(TimeSpan? value) => ReloadHistory();
    partial void OnHistoryToDateChanged(DateTime? value) => ReloadHistory();
    partial void OnHistoryToTimeChanged(TimeSpan? value) => ReloadHistory();

    private void ReloadHistory()
    {
        ClearHistory("");
        ShowHistory();
    }

    private bool IsHistoryTab => PageIndex == 2 && WorkloadTabIndex == 1;

    /// <summary>Reads Query Store when its tab is on screen; waits its turn if something else is loading.</summary>
    private void ShowHistory()
    {
        if (!IsHistoryTab || !IsConnected || IsDisconnecting || _closing) return;
        if (_overview?.QueryStoreState is not ("READ_ONLY" or "READ_WRITE"))
        {
            HistoryNotice = "Query Store isn't available here. It has to be turned on for the connected database.";
            return;
        }
        if (IsBusy) { _historyWanted = true; return; }
        _historyWanted = false;
        HistoryLoad = LoadHistoryAsync();
    }

    partial void OnHistoryRankingIndexChanged(int value) => RankHistory();

    private void ClearHistory(string notice)
    {
        _historyRows = []; SelectedHistory = null; History = [];
        HistoryNotice = notice;
    }

    private void RankHistory()
    {
        static double Per(double total, long calls) => calls > 0 ? total / calls : 0;
        var selected = SelectedHistory?.Id;
        History = _historyRows.OrderByDescending(r => HistoryRankingIndex switch
        {
            1 => r.TotalCpuMilliseconds,
            2 => Per(r.TotalDurationMilliseconds, r.Executions),
            3 => Per(r.TotalCpuMilliseconds, r.Executions),
            4 => r.Executions,
            5 => r.TotalLogicalReads,
            6 => r.TotalUsedMemoryBytes,
            _ => (double)r.TotalDurationMilliseconds
        }).Select(r => new HistoryRow(r)).ToArray();
        SelectedHistory = History.FirstOrDefault(r => r.Id == selected);
    }

    private bool TryGetRange(out DateTimeOffset from, out DateTimeOffset to)
    {
        to = DateTimeOffset.Now;
        if (!IsCustomRange)
        {
            from = to.AddHours(HistoryRangeIndex switch { 0 => -1, 1 => -6, 3 => -168, _ => -24 });
            return true;
        }
        return TryCombine(HistoryFromDate, HistoryFromTime, HistoryToDate, HistoryToTime, out from, out to);
    }

    private static (DateTime, TimeSpan, DateTime, TimeSpan) LastHour()
    {
        var now = DateTime.Now;
        var end = now.Date.AddMinutes(Math.Floor(now.TimeOfDay.TotalMinutes) + 1);
        var start = end.AddHours(-1);
        return (start.Date, start.TimeOfDay, end.Date, end.TimeOfDay);
    }

    // The pickers hand over date and time separately, in this computer's time zone.
    private static bool TryCombine(DateTime? fromDate, TimeSpan? fromTime, DateTime? toDate, TimeSpan? toTime,
        out DateTimeOffset from, out DateTimeOffset to)
    {
        from = to = default;
        if (fromDate is not { } a || fromTime is not { } b || toDate is not { } c || toTime is not { } e) return false;
        from = new DateTimeOffset(DateTime.SpecifyKind(a.Date + b, DateTimeKind.Local));
        to = new DateTimeOffset(DateTime.SpecifyKind(c.Date + e, DateTimeKind.Local));
        return from < to;
    }

    public string[] Rankings { get; } = ["Total CPU", "Average CPU", "Average elapsed", "Executions", "Page reads", "Memory used"];
    [ObservableProperty] private string _host = "localhost";
    [ObservableProperty] private string _port = "1433";
    [ObservableProperty] private string _database = "master";
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _trustServerCertificate;
    [ObservableProperty] private bool _isConnecting;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isDisconnecting;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _autoRefresh = true;
    [ObservableProperty] private bool _isStale;
    [ObservableProperty] private string _errorMessage = "";
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private string _connectionLabel = "Not connected";
    [ObservableProperty] private string _serverLabel = "";
    [ObservableProperty] private string _hardwareLabel = "";
    [ObservableProperty] private string _queryStoreLabel = "Not checked";
    [ObservableProperty] private string _sampleStatus = "No sample collected";
    [ObservableProperty] private string _headline = "Waiting for the first sample";
    [ObservableProperty] private string _headlineDetail = "A snapshot describes observed work, not overall server health.";
    [ObservableProperty] private string _activeCount = "—";
    [ObservableProperty] private string _blockedCount = "—";
    [ObservableProperty] private string _grantWaitCount = "—";
    [ObservableProperty] private string _transactionCount = "—";
    [ObservableProperty] private string _grantSummary = "No sample collected";
    [ObservableProperty] private string _waitCaption = "A second live sample is needed to calculate wait deltas.";
    [ObservableProperty] private string _limitNotice = "";
    [ObservableProperty] private string _storageNotice = "";
    [ObservableProperty] private string _historyNotice = "";
    [ObservableProperty] private string _indexNotice = "";
    [ObservableProperty] private int _pageIndex;
    [ObservableProperty] private int _workloadTabIndex;
    [ObservableProperty] private int _storageTabIndex;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _attentionOnly;
    [ObservableProperty] private int _rankingIndex;
    [ObservableProperty] private IReadOnlyList<SessionRow> _sessions = [];
    [ObservableProperty] private IReadOnlyList<QueryRow> _queries = [];
    [ObservableProperty] private IReadOnlyList<TableRow> _tables = [];
    [ObservableProperty] private IReadOnlyList<FileRow> _files = [];
    [ObservableProperty] private IReadOnlyList<WaitRow> _waits = [];
    [ObservableProperty] private IReadOnlyList<IndexRow> _indexCandidates = [];
    [ObservableProperty] private IReadOnlyList<HistoryRow> _history = [];
    [ObservableProperty] private SessionRow? _selectedSession;
    [ObservableProperty] private QueryRow? _selectedQuery;
    [ObservableProperty] private HistoryRow? _selectedHistory;

    public int[] RefreshChoices => AppSettings.RefreshChoices;
    public int[] ActivityRowChoices => AppSettings.ActivityRowChoices;
    public int[] TopQueryChoices => AppSettings.TopQueryChoices;
    public int[] TableChoices => AppSettings.TableChoices;
    public int[] HistoryChoices => AppSettings.HistoryChoices;
    public int[] IndexChoices => AppSettings.IndexChoices;
    public bool MaskSql { get => _settings.Current.MaskSql; set => ChangeSettings(_settings.Current with { MaskSql = value }); }
    public int RefreshSeconds { get => _settings.Current.RefreshSeconds; set => ChangeSettings(_settings.Current with { RefreshSeconds = value }); }
    public int ActivityRows { get => _settings.Current.ActivityRows; set => ChangeSettings(_settings.Current with { ActivityRows = value }); }
    public int TopQueries { get => _settings.Current.TopQueries; set => ChangeSettings(_settings.Current with { TopQueries = value }); }
    public int TableLimit { get => _settings.Current.Tables; set => ChangeSettings(_settings.Current with { Tables = value }); }
    public int HistoryLimit { get => _settings.Current.HistoryQueries; set => ChangeSettings(_settings.Current with { HistoryQueries = value }); }
    public int IndexLimit { get => _settings.Current.IndexRows; set => ChangeSettings(_settings.Current with { IndexRows = value }); }
    public bool IsUnmasked => !MaskSql;
    public string SidebarNote => MaskSql ? "Local workspace. No data is uploaded. SQL values are masked."
        : "Local workspace. No data is uploaded. SQL values are NOT masked.";
    public bool ShowSettings => PageIndex == 4;

    private void ChangeSettings(AppSettings next)
    {
        next = next.Sanitized();
        var previous = _settings.Current;
        if (next == previous) return;
        if (!_settings.Update(next)) Notice = "The setting applies now but could not be saved for next time.";
        // The refresh interval, recording and the attention limits leave the data on screen valid.
        if (next with { RefreshSeconds = previous.RefreshSeconds, RecordHistory = previous.RecordHistory, BlockedSeconds = previous.BlockedSeconds,
                TransactionMinutes = previous.TransactionMinutes, RunningSeconds = previous.RunningSeconds } != previous) DiscardData();
        else BuildAttention();
        foreach (var name in new[] { nameof(BlockedSeconds), nameof(TransactionMinutes), nameof(RunningSeconds), nameof(RecordHistory), nameof(MaskSql), nameof(RefreshSeconds), nameof(ActivityRows), nameof(TopQueries), nameof(TableLimit),
            nameof(HistoryLimit), nameof(IndexLimit), nameof(IsUnmasked), nameof(SidebarNote), nameof(FilterSummary) }) OnPropertyChanged(name);
        ShowPastActivity();
        ShowHistory();
    }

    private void DiscardData()
    {
        _settingsRevision++;
        ClearRecorded();
        ClearOverview();
        _live = null; _workload = null; _storage = null;
        SelectedSession = null; SelectedQuery = null; SelectedHistory = null;
        Sessions = []; Queries = []; Tables = []; Files = []; Waits = [];
        LimitNotice = "";
        ActiveCount = BlockedCount = GrantWaitCount = TransactionCount = "—";
        Headline = "Waiting for the first sample";
        GrantSummary = "No sample collected";
        WaitCaption = "A second live sample is needed to calculate wait deltas.";
        ClearHistory("");
        ClearIndexes("");
    }

    public string PauseLabel => AutoRefresh ? "❚❚ Pause" : "▶ Resume";
    [RelayCommand]
    private void ToggleRefresh() => AutoRefresh = !AutoRefresh;

    public bool ShowConnection => !IsConnected;
    public bool CanEditConnection => !IsConnecting;
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasNotice => !string.IsNullOrEmpty(Notice);
    public bool HasLimit => !string.IsNullOrEmpty(LimitNotice);
    public bool HasSelectedSession => SelectedSession is not null;
    public bool HasSelectedQuery => SelectedQuery is not null;
    public bool HasSelectedHistory => SelectedHistory is not null;
    public bool ShowOverview => PageIndex == 0;
    public bool ShowActivity => PageIndex == 1;
    public bool ShowWorkload => PageIndex == 2;
    public bool ShowStorage => PageIndex == 3;
    public string PageTitle => Pages[Math.Clamp(PageIndex, 0, Pages.Length - 1)];
    public string PageDescription => PageIndex switch
    {
        0 => "Server-wide signals · observations, not an automatic diagnosis",
        1 => IsPastActivity ? "What QueryLens saw on this server while connected · kept for 24 hours"
            : "Server-wide user activity · active sessions and idle sessions holding transactions",
        2 => "Server-wide cached statements · cumulative work, not just this monitoring session",
        4 => "Changes apply immediately",
        _ => "Connected database only · metadata is cached for 60 seconds"
    };
    public string FilterSummary => PageIndex switch
    {
        1 => $"{Sessions.Count:N0} of {_live?.Sessions.Count ?? 0:N0} captured rows · filters run locally",
        2 => $"{Queries.Count:N0} of {_workload?.Queries.Count ?? 0:N0} candidates · top {TopQueries} per server ranking",
        3 => $"{Tables.Count:N0} of {_storage?.Tables.Count ?? 0:N0} captured tables · filters run locally",
        _ => ""
    };
    public string MonitoringLabel => PageIndex == 4 ? "SETTINGS" : IsOnDemandPage ? "ON DEMAND" : IsStale ? "PAUSED · LAST GOOD DATA" : AutoRefresh ? "AUTO REFRESH" : "PAUSED";
    public bool NoSessions => Sessions.Count == 0 && !IsBusy;
    public bool NoQueries => Queries.Count == 0 && !IsBusy;
    public bool NoTables => Tables.Count == 0 && !IsBusy;
    public string ActivityEmptyText => _live is null ? "No activity sample yet. Check connection status and monitoring access above."
        : _live.Sessions.Count > 0 ? "No captured sessions match these filters."
        : "Nothing is running right now. Short requests can finish between samples.";
    public string QueryEmptyText => _workload is null ? "No workload sample yet. Check connection status and monitoring access above."
        : "No cached candidates match this view. Clear the filter or refresh after running a workload.";
    public string TableEmptyText => _storage is null ? "No storage sample yet. Check connection status and database permissions above."
        : "No captured tables match this view.";

    private bool CanConnect() => !IsConnecting && !IsConnected && !_closing;
    private bool CanRefresh() => IsConnected && !IsBusy && !IsDisconnecting && !_closing;
    private bool IsOnDemandPage => PageIndex == 4 || (PageIndex == 2 && WorkloadTabIndex == 1) || (PageIndex == 3 && StorageTabIndex == 2);
    private bool CanRefreshPage() => CanRefresh() && !IsOnDemandPage && (PageIndex == 3 || _overview?.CanMonitor == true);
    private bool CanDisconnect() => IsConnected && !IsDisconnecting;
    private bool CanPressRefresh() => IsHistoryTab
        ? CanRefresh() && _overview?.QueryStoreState is "READ_ONLY" or "READ_WRITE"
        : IsIndexTab ? CanRefresh() && _overview?.CanMonitor == true
        : CanRefreshPage();

    [RelayCommand(CanExecute = nameof(CanConnect), IncludeCancelCommand = true)]
    private async Task ConnectAsync(CancellationToken token)
    {
        ErrorMessage = "";
        if (string.IsNullOrWhiteSpace(Host) || string.IsNullOrWhiteSpace(Database) || string.IsNullOrWhiteSpace(Username) || string.IsNullOrEmpty(Password))
        { ErrorMessage = "Enter a host, database, SQL username and password."; return; }
        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
        { ErrorMessage = "Port must be a number between 1 and 65535."; return; }
        if (Host.Any(char.IsWhiteSpace) || Host.IndexOfAny([',', ';', '\\', '/', '=']) >= 0)
        { ErrorMessage = "Use a hostname or IP address without an instance name or connection-string fields. Enter the TCP port separately."; return; }
        IsConnecting = true;
        DiagnosticsConnection? opened = null;
        try
        {
            opened = await factory.OpenAsync(new DbConnectionInfo
            {
                Host = Host.Trim(), Port = port, DatabaseName = Database.Trim(), Username = Username.Trim(),
                Password = Password, TrustServerCertificate = TrustServerCertificate
            }, token);
            var overview = await opened.Session.InspectAsync(token);
            token.ThrowIfCancellationRequested();
            _connection = opened;
            opened = null;
            _overview = overview;
            _lifetime = new CancellationTokenSource();
            var password = Password;
            Password = "";
            ConnectionLabel = $"{Host}:{Port} / {Database}";
            ServerLabel = $"SQL Server {overview.Server.Version} · {overview.Server.Edition}";
            HardwareLabel = overview.Hardware is { } h
                ? $"{h.LogicalCpus} visible logical CPUs · {Display.Bytes(h.PhysicalMemoryBytes)} visible RAM · uptime at connection: {Display.Uptime(overview.Uptime)}. VM/container limits can differ."
                : "Hardware visibility is unavailable for this login.";
            QueryStoreLabel = overview.QueryStoreState;
            Notice = overview.Notice;
            IsStale = false;
            AutoRefresh = overview.CanMonitor;
            IsConnected = true;
            PageIndex = 0;
            RememberConnection(password);
            if (!overview.CanMonitor)
            {
                Headline = "Monitoring access is limited";
                HeadlineDetail = "Connection succeeded. Empty counters would be misleading, so live collection is disabled.";
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { ErrorMessage = "Connection cancelled."; }
        catch (Exception e) { ReportError(e); }
        finally
        {
            if (opened is not null) await opened.DisposeAsync();
            IsConnecting = false;
        }
        if (IsConnected && !_closing)
        {
            _pollTask = PollAsync(_lifetime!.Token);
            StartRecording(_lifetime.Token);
            await RequestRefreshAsync(false);
            ShowOverviewHistory();
        }
    }

    [RelayCommand(CanExecute = nameof(CanPressRefresh))]
    private Task RefreshAsync()
    {
        if (IsHistoryTab) { ShowHistory(); return HistoryLoad; }
        if (IsIndexTab) { ShowIndexes(); return IndexLoad; }
        return PageIndex == 1 && IsPastActivity ? LoadRecordedAsync() : RequestRefreshAsync(true);
    }

    private Task RequestRefreshAsync(bool force)
    {
        if (!CanRefreshPage() || _connection is null || _lifetime is null || _lifetime.IsCancellationRequested)
            return Task.CompletedTask;
        if (PageIndex < 3 && _overview?.CanMonitor != true) return Task.CompletedTask;
        IsBusy = true;
        _refreshTask = RefreshCoreAsync(_connection, PageIndex, force, _lifetime.Token);
        return _refreshTask;
    }

    private async Task RefreshCoreAsync(DiagnosticsConnection connection, int page, bool force, CancellationToken token)
    {
        var revision = _settingsRevision;
        try
        {
            var session = connection.Session;
            DateTimeOffset at;
            if (page is 0 or 1)
            {
                var snapshot = await session.GetLiveAsync(force, token);
                token.ThrowIfCancellationRequested();
                if (revision != _settingsRevision) return;
                if (_live?.CapturedAt != snapshot.CapturedAt) ApplyLive(snapshot);
                at = snapshot.CapturedAt;
            }
            else if (page == 2)
            {
                var workload = await session.GetWorkloadAsync(force, token);
                token.ThrowIfCancellationRequested();
                if (revision != _settingsRevision) return;
                _workload = workload;
                ApplyFilters();
                at = _workload.CapturedAt;
            }
            else
            {
                var storage = await session.GetStorageAsync(force, token);
                token.ThrowIfCancellationRequested();
                if (revision != _settingsRevision) return;
                _storage = storage;
                Files = _storage.Files.Select(f => new FileRow(f)).ToArray();
                StorageNotice = _storage.IsLimited ? $"Showing the {_storage.Tables.Count:N0} largest tables, not the complete database inventory." : "Size figures are allocated space, not storage latency or fragmentation.";
                ApplyFilters();
                at = _storage.CapturedAt;
            }
            if (PageIndex == page && !IsOnDemandPage)
                SampleStatus = $"Captured {at.ToLocalTime():yyyy-MM-dd HH:mm:ss} (local) · {(page == 2 ? "30s cache" : page == 3 ? "60s cache" : $"every {RefreshSeconds}s")}";
            ErrorMessage = "";
            IsStale = false;
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception e) { ReportError(e); }
        finally
        {
            IsBusy = false;
            // Results collected under old settings were dropped; collect again.
            if (revision != _settingsRevision && !token.IsCancellationRequested) _ = RequestRefreshAsync(false);
        }
        // A page switch during a query doesn't launch a second operation on the adapter.
        if (!token.IsCancellationRequested && PageIndex != page && !IsStale)
            _ = RequestRefreshAsync(false);
    }

    private async Task PollAsync(CancellationToken token)
    {
        try
        {
            var waited = 0;
            var sinceRecorded = 0;
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token);
                // A range that ends now keeps moving, so re-read it now and then.
                if (++sinceRecorded >= 30)
                {
                    sinceRecorded = 0;
                    if (AutoRefresh && !IsCustomRecordedRange) ShowPastActivity();
                    if (AutoRefresh) ShowOverviewHistory();
                }
                if (++waited < RefreshSeconds) continue;
                waited = 0;
                if (AutoRefresh) await RequestRefreshAsync(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private Task LoadHistoryAsync() => RunExtraAsync(async (session, token) =>
    {
        if (!TryGetRange(out var from, out var to))
        {
            ClearHistory("Pick both dates and times, with From earlier than To.");
            return;
        }
        var range = (HistoryRangeIndex, HistoryFromDate, HistoryFromTime, HistoryToDate, HistoryToTime);
        var revision = _settingsRevision;
        var rows = await session.GetHistoryAsync(from, to, token);
        if (revision != _settingsRevision || range != (HistoryRangeIndex, HistoryFromDate, HistoryFromTime, HistoryToDate, HistoryToTime)) return;
        _historyRows = rows;
        RankHistory();
        if (rows.Count == 0)
        {
            HistoryNotice = $"Query Store has nothing for {from.ToLocalTime():d MMM HH:mm} to {to.ToLocalTime():d MMM HH:mm}.";
            return;
        }
        var end = rows[0].CoveredTo < DateTimeOffset.Now ? rows[0].CoveredTo : DateTimeOffset.Now;
        HistoryNotice = $"{rows.Count} queries · {Database} · covers {rows[0].CoveredFrom.ToLocalTime():d MMM HH:mm} to {end.ToLocalTime():d MMM HH:mm} (your time). Query Store counts whole time slots, so this can be wider than the range you chose.";
    });

    private bool IsIndexTab => PageIndex == 3 && StorageTabIndex == 2;
    private bool _indexesWanted;
    private IReadOnlyList<StatisticRow> _allStatistics = [];
    [ObservableProperty] private IReadOnlyList<StatisticRow> _statistics = [];
    [ObservableProperty] private bool _showUnchangedStatistics;
    public Task IndexLoad { get; private set; } = Task.CompletedTask;
    public bool NoChangedStatistics => _allStatistics.Count > 0 && Statistics.Count == 0;

    partial void OnShowUnchangedStatisticsChanged(bool value) => ShowStatistics();

    private void ShowStatistics()
    {
        Statistics = _allStatistics.Where(r => ShowUnchangedStatistics || r.Modified is not 0).ToArray();
        OnPropertyChanged(nameof(NoChangedStatistics));
    }

    private void ClearIndexes(string notice)
    {
        _allStatistics = []; IndexCandidates = [];
        ShowStatistics();
        IndexNotice = notice;
    }

    /// <summary>Reads index evidence when its tab is on screen; waits its turn if something else is loading.</summary>
    private void ShowIndexes()
    {
        if (!IsIndexTab || !IsConnected || IsDisconnecting || _closing) return;
        if (_overview?.CanMonitor != true)
        {
            IndexNotice = "This login can't view server state, which index evidence needs.";
            return;
        }
        if (IsBusy) { _indexesWanted = true; return; }
        _indexesWanted = false;
        IndexLoad = LoadIndexesAsync();
    }

    private Task LoadIndexesAsync() => RunExtraAsync(async (session, token) =>
    {
        var revision = _settingsRevision;
        var snapshot = await session.GetIndexesAsync(token);
        if (revision != _settingsRevision) return;
        IndexCandidates = IndexRow.From(snapshot.Candidates);
        _allStatistics = snapshot.Statistics.Select(s => new StatisticRow(s)).ToArray();
        ShowStatistics();
        IndexNotice = $"{IndexCandidates.Count} suggestions, best first · captured {snapshot.CapturedAt.ToLocalTime():HH:mm:ss} · counted since SQL Server last started.";
    });

    private Task RunExtraAsync(Func<IDiagnosticsSession, CancellationToken, Task> operation)
    {
        if (!CanRefresh() || _connection is null || _lifetime is null) return Task.CompletedTask;
        IsBusy = true;
        _refreshTask = ExtraCoreAsync(operation, _connection.Session, PageIndex, _lifetime.Token);
        return _refreshTask;
    }
    private async Task ExtraCoreAsync(Func<IDiagnosticsSession, CancellationToken, Task> operation, IDiagnosticsSession session, int page, CancellationToken token)
    {
        try { await operation(session, token); token.ThrowIfCancellationRequested(); ErrorMessage = ""; }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception e) { ReportError(e); }
        finally { IsBusy = false; }
        if (!token.IsCancellationRequested && PageIndex != page && !IsStale)
            _ = RequestRefreshAsync(false);
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private async Task DisconnectAsync()
    {
        IsDisconnecting = true;
        try
        {
            _lifetime?.Cancel();
            await Task.WhenAll(_pollTask, _refreshTask, _recordTask);
            if (_connection is not null) await _connection.DisposeAsync();
        }
        finally
        {
            _connection = null; _overview = null; _live = null; _workload = null; _storage = null;
            _lifetime?.Dispose(); _lifetime = null;
            Sessions = []; Queries = []; Tables = []; Files = []; Waits = [];
            SelectedSession = null; SelectedQuery = null; SelectedHistory = null;
            IsConnected = false; IsBusy = false; IsStale = false;
            ActiveCount = BlockedCount = GrantWaitCount = TransactionCount = "—";
            Notice = ErrorMessage = LimitNotice = SearchText = "";
            Headline = "Waiting for the first sample";
            SampleStatus = "No sample collected";
            WaitCaption = "A second live sample is needed to calculate wait deltas.";
            ClearHistory("");
            ClearIndexes("");
            ClearRecorded();
            ClearOverview();
            UpdateLastRecorded();
            // Put the saved details back, so reconnecting is one press.
            LoadConnections();
            IsDisconnecting = false;
        }
    }

    public async Task ShutdownAsync()
    {
        _closing = true;
        ConnectCommand.Cancel();
        _lifetime?.Cancel();
        if (ConnectCommand.ExecutionTask is { } connectTask) await connectTask;
        if (DisconnectCommand.ExecutionTask is { IsCompleted: false } disconnectTask) await disconnectTask;
        else if (IsConnected) await DisconnectAsync();
    }

    private void ReportError(Exception exception)
    {
        logger.LogError(exception, "Dashboard operation failed");
        ErrorMessage = UserError.Describe(exception);
        IsStale = IsConnected;
        AutoRefresh = false;
    }

    private void ApplyLive(LiveSnapshot snapshot)
    {
        if (_live is not null)
        {
            var delta = WaitDelta.Between(_live, snapshot);
            Waits = delta.Waits.Select(w => new WaitRow(w.Name, w.Milliseconds, w.Tasks)).ToArray();
            WaitCaption = delta.Reset ? "Wait counters reset. Establishing a new baseline."
                : $"Instance-wide wait deltas across {delta.Seconds:N1}s · task waits overlap; these are not percentages of elapsed time.";
        }
        _live = snapshot;
        var rows = snapshot.Sessions;
        var active = rows.Where(s => s.StartTime.HasValue).Select(s => s.SessionId).Distinct().Count();
        var blocked = rows.Count(s => s.Reason == SlowReason.Lock);
        var grantWaiters = snapshot.Grants.Count(g => g.GrantedBytes is null && g.WaitMilliseconds is not null);
        var transactions = rows.Where(s => s.OpenTransactionCount > 0).Select(s => s.SessionId).Distinct().Count();
        ActiveCount = active.ToString("N0"); BlockedCount = blocked.ToString("N0");
        GrantWaitCount = grantWaiters.ToString("N0"); TransactionCount = transactions.ToString("N0");
        GrantSummary = $"{Display.Bytes(snapshot.Grants.Sum(g => g.GrantedBytes ?? 0))} granted across captured requests · {Display.Bytes(snapshot.Grants.Sum(g => g.UsedBytes ?? 0))} in use. Workspace is not total SQL Server memory.";
        LimitNotice = snapshot.IsLimited ? $"Capture capped at {ActivityRows:N0} activity rows or grants. Counts describe the captured subset, not server totals." : "";
        Headline = grantWaiters > 0 ? "Requests are waiting for memory" : active > 0 ? "Nothing is blocked" : "Nothing is blocked · no requests running";
        BuildAttention();
        HeadlineDetail = $"{Display.Duration(snapshot.CollectionMs)} to collect this sample. Short requests may finish between samples; no observed wait is not a health guarantee.";
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        var search = SearchText.Trim();
        bool Matches(params string?[] fields) => search.Length == 0 || fields.Any(f => f?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
        var selectedId = SelectedSession?.Id;
        Sessions = (_live?.Sessions ?? []).Select(s => new SessionRow(s))
            .Where(s => (!AttentionOnly || s.NeedsAttention) && (!BlockedOnly || s.IsBlocked) && Matches(s.Id.ToString(), s.Database, s.Application, s.Wait, s.State, s.Preview)).ToArray();
        SelectedSession = Sessions.FirstOrDefault(s => s.Id == selectedId);
        var queryId = SelectedQuery is { } q ? q.Database + q.Identity : null;
        var queries = (_workload?.Queries ?? []).Select(q => new QueryRow(q)).Where(q => Matches(q.Database, q.Identity, q.Preview));
        Queries = (RankingIndex switch
        {
            1 => queries.OrderByDescending(q => q.Source.Executions > 0 ? (double)q.Source.TotalCpuMilliseconds / q.Source.Executions : 0),
            2 => queries.OrderByDescending(q => q.Source.Executions > 0 ? (double)q.Source.TotalDurationMilliseconds / q.Source.Executions : 0),
            3 => queries.OrderByDescending(q => q.Calls),
            4 => queries.OrderByDescending(q => q.Source.TotalLogicalReads),
            5 => queries.OrderByDescending(q => q.Source.TotalUsedMemoryBytes),
            _ => queries.OrderByDescending(q => q.Source.TotalCpuMilliseconds)
        }).ToArray();
        SelectedQuery = Queries.FirstOrDefault(q => q.Database + q.Identity == queryId);
        Tables = (_storage?.Tables ?? []).Select(t => new TableRow(t)).Where(t => Matches(t.Name)).ToArray();
        ShowRecordedRows();
        OnPropertyChanged(nameof(FilterSummary));
    }

    partial void OnSessionsChanged(IReadOnlyList<SessionRow> value) { OnPropertyChanged(nameof(NoSessions)); OnPropertyChanged(nameof(ActivityEmptyText)); }
    partial void OnQueriesChanged(IReadOnlyList<QueryRow> value) { OnPropertyChanged(nameof(NoQueries)); OnPropertyChanged(nameof(QueryEmptyText)); }
    partial void OnTablesChanged(IReadOnlyList<TableRow> value) { OnPropertyChanged(nameof(NoTables)); OnPropertyChanged(nameof(TableEmptyText)); }
    partial void OnSearchTextChanged(string value) => ApplyFilters();
    partial void OnAttentionOnlyChanged(bool value) => ApplyFilters();
    partial void OnRankingIndexChanged(int value) => ApplyFilters();
    partial void OnSelectedSessionChanged(SessionRow? value) => OnPropertyChanged(nameof(HasSelectedSession));
    partial void OnSelectedQueryChanged(QueryRow? value) => OnPropertyChanged(nameof(HasSelectedQuery));
    partial void OnSelectedHistoryChanged(HistoryRow? value) => OnPropertyChanged(nameof(HasSelectedHistory));
    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnNoticeChanged(string value) => OnPropertyChanged(nameof(HasNotice));
    partial void OnLimitNoticeChanged(string value) => OnPropertyChanged(nameof(HasLimit));
    partial void OnIsStaleChanged(bool value) => OnPropertyChanged(nameof(MonitoringLabel));
    partial void OnAutoRefreshChanged(bool value)
    {
        OnPropertyChanged(nameof(MonitoringLabel));
        OnPropertyChanged(nameof(PauseLabel));
    }
    partial void OnPageIndexChanged(int value)
    {
        foreach (var name in new[] { nameof(ShowOverview), nameof(ShowActivity), nameof(ShowWorkload), nameof(ShowStorage), nameof(ShowSettings), nameof(PageTitle), nameof(PageDescription), nameof(FilterSummary), nameof(MonitoringLabel) }) OnPropertyChanged(name);
        SearchText = "";
        SampleStatus = IsOnDemandPage ? "" : "Loading this view…";
        UpdateCommands();
        _ = RequestRefreshAsync(false);
        ShowPastActivity();
        ShowHistory();
        ShowIndexes();
        ShowOverviewHistory();
    }
    partial void OnWorkloadTabIndexChanged(int value)
    {
        OnSubpageChanged();
        ShowHistory();
    }
    partial void OnStorageTabIndexChanged(int value)
    {
        OnSubpageChanged();
        ShowIndexes();
    }
    private void OnSubpageChanged()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(MonitoringLabel));
        if (IsOnDemandPage) SampleStatus = "";
        else _ = RequestRefreshAsync(false);
    }
    partial void OnIsConnectingChanged(bool value) { OnPropertyChanged(nameof(CanEditConnection)); UpdateCommands(); }
    partial void OnIsConnectedChanged(bool value) { OnPropertyChanged(nameof(ShowConnection)); UpdateCommands(); }
    partial void OnIsBusyChanged(bool value)
    {
        UpdateCommands();
        OnPropertyChanged(nameof(NoSessions)); OnPropertyChanged(nameof(NoQueries)); OnPropertyChanged(nameof(NoTables));
        if (!value && _historyWanted) ShowHistory();
        if (!value && _indexesWanted) ShowIndexes();
    }
    partial void OnIsDisconnectingChanged(bool value) => UpdateCommands();
    private void UpdateCommands()
    {
        ConnectCommand.NotifyCanExecuteChanged(); RefreshCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
    }
}
