using QueryLens.Data.Models;
using QueryLens.Desktop.Services;
using QueryLens.History;

namespace QueryLens.Desktop.Tests;

internal sealed class FakeFactory(FakeSession session) : IDiagnosticsSessionFactory
{
    public int OpenCalls { get; private set; }
    public int Disposals { get; private set; }
    public Task<DiagnosticsConnection> OpenAsync(DbConnectionInfo info, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        OpenCalls++;
        return Task.FromResult(new DiagnosticsConnection(session, () => { Disposals++; return ValueTask.CompletedTask; }));
    }
}

internal sealed class FakeSession : IDiagnosticsSession
{
    public int LiveCalls, WorkloadCalls, StorageCalls, HistoryCalls, IndexCalls;
    public bool Permission = true;
    public IReadOnlyList<QueryCounter> Counters = [];
    public (DateTimeOffset From, DateTimeOffset To) HistoryRange;
    public bool FailLive;
    public bool Dropped, FailReconnect;
    public int Reconnects;
    public bool IsConnected => !Dropped;
    public Task ReconnectAsync(CancellationToken token)
    {
        Reconnects++;
        if (FailReconnect) throw new IOException("test reconnect failure");
        Dropped = false;
        return Task.CompletedTask;
    }
    public bool FailDeadlocks, FailWorkload;
    public TaskCompletionSource? Hold;
    public ConnectionOverview Overview => new(new ServerInfo("16.0.1", "Test"), Permission,
        new ServerHardware(4, 4, 2L * 1024 * 1024 * 1024), TimeSpan.FromHours(2), "READ_WRITE", Permission ? "" : "Limited permission");
    public Task<ConnectionOverview> InspectAsync(CancellationToken token) => Task.FromResult(Overview);
    public static ActiveSession SampleSession(int id = 51, string application = "ExampleApp", string? wait = null, int? blocker = null) =>
        new(id, "login", "host", application, "example", wait is null ? "running" : "suspended", "SELECT", wait,
            wait is null ? null : 30, null, blocker, 2, 1024, 1024, DateTime.UtcNow, 0, 40, 12, 0, 60,
            "SELECT ? AS value", "EXEC example @id = ?");
    public static QueryStat SampleQuery() => new("example", "0x1234", 100, 2000, 5000, 400, 1024, 512, 0, 2, DateTime.UtcNow, "SELECT ?", 250, 180);
    public async Task<LiveSnapshot> GetLiveAsync(bool force, CancellationToken token, TimeSpan? maximumAge = null)
    {
        LiveCalls++;
        if (Hold is not null) await Hold.Task.WaitAsync(token);
        if (FailLive) throw new IOException("test collection failure");
        return new(DateTimeOffset.UtcNow, 4,
            [SampleSession(), SampleSession(52, "OtherApp", "LCK_M_S", 51)], [],
            [new WaitStat("PAGEIOLATCH_SH", LiveCalls * 2, LiveCalls * 10, 10, 0, false)], false);
    }
    public DeadlockList DeadlockData = new([], 0);
    public Task<DeadlockList> GetDeadlocksAsync(CancellationToken token, DateTime? fromUtc = null, DateTime? toUtc = null) =>
        FailDeadlocks ? throw new IOException("test deadlock failure") : Task.FromResult(DeadlockData with
        {
            Items = DeadlockData.Items.Where(d => !(d.OccurredUtc < fromUtc) && !(d.OccurredUtc > toUtc)).ToArray()
        });
    public Task<WorkloadSnapshot> GetWorkloadAsync(bool force, CancellationToken token)
    {
        WorkloadCalls++;
        if (FailWorkload) throw new IOException("test workload failure");
        return Task.FromResult(new WorkloadSnapshot(DateTimeOffset.UtcNow, [SampleQuery()]));
    }
    public Task<StorageSnapshot> GetStorageAsync(bool force, CancellationToken token)
    {
        StorageCalls++;
        return Task.FromResult(new StorageSnapshot(DateTimeOffset.UtcNow, [new("dbo", "Orders", 1000, 8192, 4096, 2048, 2048)], [], false));
    }
    public Task<CounterReading> GetCountersAsync(DateTime? since, CancellationToken token) =>
        Task.FromResult(new CounterReading(new DateTime(2026, 1, 1, 12, 0, 0), Counters, [], true));
    public Task<IndexSnapshot> GetIndexesAsync(CancellationToken token)
    {
        IndexCalls++;
        return Task.FromResult(new IndexSnapshot(DateTimeOffset.UtcNow, [], []));
    }
    public bool MayTrace = true;
    public int TraceStarts, TraceStops;
    public bool Tracing;
    public IReadOnlyList<TracedCall> Calls = [];
    public Task<bool> CanTraceAsync(CancellationToken token) => Task.FromResult(MayTrace);
    public Task StartTraceAsync(CancellationToken token) { TraceStarts++; Tracing = true; return Task.CompletedTask; }
    public Task<TraceBatch?> ReadTraceAsync(CancellationToken token) => Task.FromResult(Tracing ? new TraceBatch(Calls, Calls.Count, Calls.Count) : null);
    public Task StopTraceAsync(CancellationToken token) { TraceStops++; Tracing = false; return Task.CompletedTask; }
    public Task<IReadOnlyList<QueryHistory>> GetHistoryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken token)
    {
        HistoryCalls++;
        HistoryRange = (from, to);
        return Task.FromResult<IReadOnlyList<QueryHistory>>(
        [
            new(1, "0x1", 10, 900, 100, 50, 8192, from, to, "SELECT ?", 20, 300, []),
            new(2, "0x2", 5, 100, 80, 700, 0, from, to, "SELECT ?, ?", 0, 40, [new("Lock", 20)])
        ]);
    }
}
