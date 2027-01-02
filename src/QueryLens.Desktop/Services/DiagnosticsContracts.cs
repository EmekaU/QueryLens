using QueryLens.Data.Models;
using QueryLens.History;

namespace QueryLens.Desktop.Services;

public sealed record ConnectionOverview(ServerInfo Server, bool CanMonitor, ServerHardware? Hardware,
    TimeSpan? Uptime, string QueryStoreState, string Notice);
public sealed record LiveSnapshot(DateTimeOffset CapturedAt, double CollectionMs,
    IReadOnlyList<ActiveSession> Sessions, IReadOnlyList<MemoryGrant> Grants,
    IReadOnlyList<WaitStat> Waits, bool IsLimited, bool Masked = true,
    IReadOnlyList<OpenTransaction>? Transactions = null);
public sealed record WorkloadSnapshot(DateTimeOffset CapturedAt, IReadOnlyList<QueryStat> Queries);
public sealed record StorageSnapshot(DateTimeOffset CapturedAt, IReadOnlyList<TableSize> Tables,
    IReadOnlyList<DatabaseFile> Files, bool IsLimited);
public sealed record IndexSnapshot(DateTimeOffset CapturedAt, IReadOnlyList<MissingIndex> Candidates,
    IReadOnlyList<StatisticsHealth> Statistics);

public interface IDiagnosticsSession
{
    /// <summary>False once the connection has been dropped. Reconnect to use the session again.</summary>
    bool IsConnected { get; }
    Task ReconnectAsync(CancellationToken token);
    Task<ConnectionOverview> InspectAsync(CancellationToken token);
    /// <param name="maximumAge">Optional stricter freshness limit for a consumer sharing the live cache.</param>
    Task<LiveSnapshot> GetLiveAsync(bool force, CancellationToken token, TimeSpan? maximumAge = null);
    Task<DeadlockList> GetDeadlocksAsync(CancellationToken token, DateTime? fromUtc = null, DateTime? toUtc = null);
    Task<WorkloadSnapshot> GetWorkloadAsync(bool force, CancellationToken token);
    Task<StorageSnapshot> GetStorageAsync(bool force, CancellationToken token);
    /// <param name="since">Server time of the previous reading; null reads every cached statement.</param>
    Task<CounterReading> GetCountersAsync(DateTime? since, CancellationToken token);
    Task<IndexSnapshot> GetIndexesAsync(CancellationToken token);
    Task<IReadOnlyList<QueryHistory>> GetHistoryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken token);
    /// <summary>Whether this login may create the event session an N+1 trace needs.</summary>
    Task<bool> CanTraceAsync(CancellationToken token);
    Task StartTraceAsync(CancellationToken token);
    /// <summary>Null when the trace is no longer running.</summary>
    Task<TraceBatch?> ReadTraceAsync(CancellationToken token);
    Task StopTraceAsync(CancellationToken token);
}

public interface IDiagnosticsSessionFactory
{
    Task<DiagnosticsConnection> OpenAsync(DbConnectionInfo info, CancellationToken token);
}

/// <summary>A connection owns its DI scope, including the adapter. Dispose only after pending operations finish.</summary>
public sealed class DiagnosticsConnection(IDiagnosticsSession session, Func<ValueTask> dispose) : IAsyncDisposable
{
    public IDiagnosticsSession Session { get; } = session;
    private bool _disposed;
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await dispose();
    }
}
