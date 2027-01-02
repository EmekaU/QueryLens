using System.Diagnostics;
using QueryLens.Data.Models;
using QueryLens.Data.SqlServer.Queries;
using QueryLens.History;

namespace QueryLens.Desktop.Services;

/// <summary>
/// Serializes access to the single-session adapter. Caches are per connection, never shared across servers.
/// Only the requested page is collected. No timer, view, or dispatcher lives in the data service.
/// </summary>
public sealed class SqlServerDiagnosticsSession(
    ServerQueries server, ActivityQueries activity, PerformanceQueries performance,
    StorageQueries storage, IndexQueries indexes, TraceQueries trace, TimeProvider clock, SettingsStore? settings = null) : IDiagnosticsSession, IDisposable
{
    private readonly SettingsStore _settings = settings ?? new SettingsStore();
    private AppSettings? _applied;
    private AppSettings _options = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ConnectionOverview? _overview;
    private LiveSnapshot? _live;
    private WorkloadSnapshot? _workload;
    private StorageSnapshot? _storage;
    private IndexSnapshot? _indexes;

    private async Task<T> SerialAsync<T>(Func<Task<T>> action, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ApplySettings();
            return await action().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public bool IsConnected => server.IsConnected;

    public Task ReconnectAsync(CancellationToken token) => SerialAsync(async () =>
    {
        await server.ReconnectAsync(token);
        return true;
    }, token);

    // Cached results reflect the settings they were collected with, so a change drops them.
    private void ApplySettings()
    {
        _options = _settings.Current;
        activity.MaskSqlText = performance.MaskSqlText = _options.MaskSql;
        if (_applied is not null && _applied != _options)
        {
            _live = null; _workload = null; _storage = null; _indexes = null;
        }
        _applied = _options;
    }

    public Task<ConnectionOverview> InspectAsync(CancellationToken token) => SerialAsync(async () =>
    {
        if (_overview is not null) return _overview;
        var info = await server.GetServerInfoAsync(token);
        var canMonitor = await activity.CanViewServerStateAsync(token);
        var hardware = canMonitor ? await performance.GetHardwareAsync(token) : null;
        var uptime = canMonitor ? await server.GetUptimeAsync(token) : (TimeSpan?)null;
        var queryStore = "Unavailable";
        var notice = canMonitor ? "" : "Connected with limited visibility. Ask your DBA to review VIEW SERVER STATE (or VIEW SERVER PERFORMANCE STATE on SQL Server 2022+). Live and cache views are disabled, not reported as empty.";
        if (Version.TryParse(info.Version, out var version) && version.Major >= 14)
        {
            try { queryStore = (await performance.GetQueryStoreStatusAsync(token)).State; }
            catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 229 or 297 or 300 or 262)
            { notice += " Query Store configuration is not visible to this login."; }
        }
        else notice += " Some collectors require SQL Server 2017 or later.";
        return _overview = new(info, canMonitor, hardware, uptime, queryStore, notice.Trim());
    }, token);

    public Task<LiveSnapshot> GetLiveAsync(bool force, CancellationToken token, TimeSpan? maximumAge = null) => SerialAsync(async () =>
    {
        RequireMonitoring();
        if (maximumAge is { } age && age <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(maximumAge));
        var freshness = TimeSpan.FromSeconds(_options.RefreshSeconds);
        if (maximumAge is { } limit && limit < freshness) freshness = limit;
        // Both the screen and recorder enter the same gate and reuse a sufficiently fresh sample.
        if (!force && _live is not null && clock.GetUtcNow() - _live.CapturedAt < freshness) return _live;
        // Recheck access: an empty DMV after revocation must not be labelled an idle server.
        if (!await activity.CanViewServerStateAsync(token)) throw new UnauthorizedAccessException();
        var timer = Stopwatch.StartNew();
        var at = clock.GetUtcNow();
        var sessions = await activity.GetActiveSessionsAsync(cancellationToken: token, top: _options.ActivityRows + 1);
        var grants = await performance.GetMemoryGrantsAsync(token, top: _options.ActivityRows + 1);
        var waits = await performance.GetWaitStatsAsync(token);
        var transactions = await activity.GetOpenTransactionsAsync(20, token);
        return _live = new(at, timer.Elapsed.TotalMilliseconds, sessions.Take(_options.ActivityRows).ToArray(),
            grants.Take(_options.ActivityRows).ToArray(), waits,
            sessions.Count > _options.ActivityRows || grants.Count > _options.ActivityRows, _options.MaskSql, transactions);
    }, token);

    public Task<DeadlockList> GetDeadlocksAsync(CancellationToken token, DateTime? fromUtc = null, DateTime? toUtc = null) => SerialAsync(async () =>
    {
        RequireMonitoring();
        return await activity.GetDeadlocksAsync(token, fromUtc: fromUtc, toUtc: toUtc);
    }, token);

    public Task<WorkloadSnapshot> GetWorkloadAsync(bool force, CancellationToken token) => SerialAsync(async () =>
    {
        RequireMonitoring();
        if (!force && _workload is not null && clock.GetUtcNow() - _workload.CapturedAt < TimeSpan.FromSeconds(30)) return _workload;
        // Top N per ranking, unioned by SQL; at most 3N rows. Cache scans are not "free".
        var at = clock.GetUtcNow();
        var rows = await performance.GetTopQueriesAsync(_options.TopQueries, token);
        return _workload = new(at, rows);
    }, token);

    public Task<CounterReading> GetCountersAsync(DateTime? since, CancellationToken token) => SerialAsync(async () =>
    {
        RequireMonitoring();
        // Read the clock first, so work that runs during the reading is picked up next time.
        var serverTime = await performance.GetServerTimeAsync(token);
        var queries = await performance.GetQueryCountersAsync(since, token);
        var waits = await performance.GetWaitStatsAsync(token);
        return new CounterReading(serverTime, queries, waits, _options.MaskSql);
    }, token);

    public Task<StorageSnapshot> GetStorageAsync(bool force, CancellationToken token) => SerialAsync(async () =>
    {
        if (!force && _storage is not null && clock.GetUtcNow() - _storage.CapturedAt < TimeSpan.FromSeconds(60)) return _storage;
        var at = clock.GetUtcNow();
        var tables = await storage.GetCurrentDatabaseTableSizesAsync(token, top: _options.Tables + 1);
        var files = await storage.GetCurrentDatabaseFilesAsync(token);
        return _storage = new(at, tables.Take(_options.Tables).ToArray(), files, tables.Count > _options.Tables);
    }, token);

    public Task<IndexSnapshot> GetIndexesAsync(CancellationToken token) => SerialAsync(async () =>
    {
        RequireMonitoring();
        if (_indexes is not null && clock.GetUtcNow() - _indexes.CapturedAt < TimeSpan.FromMinutes(1)) return _indexes;
        var at = clock.GetUtcNow();
        var candidates = await indexes.GetMissingIndexesAsync(_options.IndexRows, token);
        var statistics = await indexes.GetStatisticsHealthAsync(_options.IndexRows, token);
        return _indexes = new(at, candidates, statistics);
    }, token);

    public Task<IReadOnlyList<QueryHistory>> GetHistoryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken token) => SerialAsync(async () =>
    {
        if (_overview?.QueryStoreState is not ("READ_WRITE" or "READ_ONLY"))
            throw new InvalidOperationException("Query Store history is unavailable for this connection.");
        return await performance.GetQueryHistoryAsync(from, to, _options.HistoryQueries, token);
    }, token);

    public Task<bool> CanTraceAsync(CancellationToken token) => SerialAsync(() => trace.CanTraceAsync(token), token);

    public Task StartTraceAsync(CancellationToken token) => SerialAsync(async () =>
    {
        await trace.StartAsync(token);
        return true;
    }, token);

    public Task<TraceBatch?> ReadTraceAsync(CancellationToken token) => SerialAsync(() => trace.ReadAsync(_options.MaskSql, token), token);

    public Task StopTraceAsync(CancellationToken token) => SerialAsync(async () =>
    {
        await trace.StopAsync(token);
        return true;
    }, token);

    private void RequireMonitoring()
    {
        if (_overview?.CanMonitor != true) throw new UnauthorizedAccessException();
    }

    public void Dispose() => _gate.Dispose();
}
