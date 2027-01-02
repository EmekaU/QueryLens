using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.History;
using QueryLens.Data;
using QueryLens.Data.Models;
using QueryLens.Data.SqlServer.Queries;
using QueryLens.Desktop.Services;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class ServiceTests
{
    [Fact]
    public async Task Live_collection_is_serialized_and_shared_across_requests()
    {
        var adapter = new CountingAdapter();
        using var session = Create(adapter, TimeProvider.System);
        var token = TestContext.Current.CancellationToken;
        await session.InspectAsync(token);
        var snapshots = await Task.WhenAll(session.GetLiveAsync(false, token), session.GetLiveAsync(false, token));
        Assert.Same(snapshots[0], snapshots[1]);
        Assert.Equal(1, adapter.Counts[typeof(ActiveSession)]);
        Assert.Equal(1, adapter.MaximumConcurrentQueries);
        Assert.False(adapter.Counts.ContainsKey(typeof(QueryStat)));
        Assert.False(adapter.Counts.ContainsKey(typeof(TableSize)));
    }

    [Fact]
    public async Task Caches_are_section_specific_and_expire_using_the_clock()
    {
        var clock = new TestClock();
        var adapter = new CountingAdapter();
        using var session = Create(adapter, clock);
        var token = TestContext.Current.CancellationToken;
        await session.InspectAsync(token);
        var first = await session.GetWorkloadAsync(false, token);
        clock.Advance(10);
        Assert.Same(first, await session.GetWorkloadAsync(false, token));
        clock.Advance(21);
        Assert.NotSame(first, await session.GetWorkloadAsync(false, token));
        Assert.Equal(2, adapter.Counts[typeof(QueryStat)]);
        Assert.False(adapter.Counts.ContainsKey(typeof(ActiveSession)));
        var storage = await session.GetStorageAsync(false, token);
        clock.Advance(30);
        Assert.Same(storage, await session.GetStorageAsync(false, token));
        Assert.Equal(1, adapter.Counts[typeof(TableSize)]);
    }

    [Fact]
    public async Task A_settings_change_drops_cached_results_and_applies_masking()
    {
        var adapter = new CountingAdapter();
        var settings = new SettingsStore();
        var activity = new ActivityQueries(adapter);
        var performance = new PerformanceQueries(adapter);
        using var session = new SqlServerDiagnosticsSession(new ServerQueries(adapter), activity, performance,
            new StorageQueries(adapter), new IndexQueries(adapter), new TraceQueries(adapter), TimeProvider.System, settings);
        var token = TestContext.Current.CancellationToken;
        await session.InspectAsync(token);
        var first = await session.GetWorkloadAsync(false, token);
        settings.Update(settings.Current with { MaskSql = false });
        Assert.NotSame(first, await session.GetWorkloadAsync(false, token));
        Assert.False(activity.MaskSqlText);
        Assert.False(performance.MaskSqlText);
    }

    [Fact]
    public async Task Revoked_permissions_are_not_an_empty_successful_sample()
    {
        var adapter = new CountingAdapter();
        using var session = Create(adapter, TimeProvider.System);
        var token = TestContext.Current.CancellationToken;
        await session.InspectAsync(token);
        adapter.Permission = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => session.GetLiveAsync(true, token));
        Assert.False(adapter.Counts.ContainsKey(typeof(ActiveSession)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Screen_and_recorder_share_one_live_read_in_either_order(bool screenFirst)
    {
        var folder = Directory.CreateTempSubdirectory("querylens-shared-sample");
        try
        {
            var adapter = new CountingAdapter();
            var clock = new TestClock();
            var settings = new SettingsStore();
            settings.Update(new AppSettings { RefreshSeconds = 60 });
            using var session = Create(adapter, clock, settings);
            var token = TestContext.Current.CancellationToken;
            await session.InspectAsync(token);
            var store = new HistoryStore(Path.Combine(folder.FullName, "history.db"), clock);
            var recorder = new HistoryRecorder(session, store, "test-server", () => true, NullLogger.Instance, clock);
            Task<LiveSnapshot> screen;
            Task recording;
            if (screenFirst)
            {
                screen = session.GetLiveAsync(false, token);
                recording = recorder.TickAsync(token);
            }
            else
            {
                recording = recorder.TickAsync(token);
                screen = session.GetLiveAsync(false, token);
            }
            await Task.WhenAll(screen, recording);
            Assert.Equal(1, adapter.Counts[typeof(ActiveSession)]);
            Assert.Equal(1, adapter.Counts[typeof(MemoryGrant)]);
            Assert.Equal(1, adapter.Counts[typeof(OpenTransaction)]);
            Assert.Equal(1, adapter.MaximumConcurrentQueries);
            Assert.Single(store.Read("test-server", clock.GetUtcNow().AddMinutes(-1), clock.GetUtcNow(), true).Requests);
            Assert.Same(await screen, await session.GetLiveAsync(false, token));

            // Off-screen recording stays fresh even with a sixty-second screen cache.
            clock.Advance(10);
            await recorder.TickAsync(token);
            Assert.Equal(2, adapter.Counts[typeof(ActiveSession)]);
            Assert.NotSame(await screen, await session.GetLiveAsync(false, token));
            Assert.Equal(2, adapter.Counts[typeof(ActiveSession)]);
        }
        finally { folder.Delete(true); }
    }

    private static SqlServerDiagnosticsSession Create(CountingAdapter adapter, TimeProvider clock, SettingsStore? settings = null) =>
        new(new ServerQueries(adapter), new ActivityQueries(adapter), new PerformanceQueries(adapter),
            new StorageQueries(adapter), new IndexQueries(adapter), new TraceQueries(adapter), clock, settings);

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(int seconds) => _now = _now.AddSeconds(seconds);
    }

    private sealed class CountingAdapter : IAdapter
    {
        public bool Permission = true;
        public Dictionary<Type, int> Counts { get; } = [];
        private int _active;
        public int MaximumConcurrentQueries { get; private set; }
        public async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            _active++;
            MaximumConcurrentQueries = Math.Max(MaximumConcurrentQueries, _active);
            Counts[typeof(T)] = Counts.GetValueOrDefault(typeof(T)) + 1;
            try
            {
                await Task.Delay(5, cancellationToken);
                object rows = typeof(T) switch
                {
                    var t when t == typeof(ServerInfo) => new[] { new ServerInfo("16.0.1", "Test") },
                    var t when t == typeof(ServerHardware) => new[] { new ServerHardware(4, 4, 1024) },
                    var t when t == typeof(QueryStoreStatus) => new[] { new QueryStoreStatus("READ_WRITE", "ON") },
                    var t when t == typeof(ActiveSession) => new[] { FakeSession.SampleSession() },
                    var t when t == typeof(MemoryGrant) => Array.Empty<MemoryGrant>(),
                    var t when t == typeof(WaitStat) => Array.Empty<WaitStat>(),
                    var t when t == typeof(OpenTransaction) => Array.Empty<OpenTransaction>(),
                    var t when t == typeof(QueryStat) => new[] { FakeSession.SampleQuery() },
                    var t when t == typeof(QueryCounter) => Array.Empty<QueryCounter>(),
                    var t when t == typeof(TableSize) => Array.Empty<TableSize>(),
                    var t when t == typeof(DatabaseFile) => Array.Empty<DatabaseFile>(),
                    _ => throw new NotSupportedException(typeof(T).Name)
                };
                return (IReadOnlyList<T>)rows;
            }
            finally { _active--; }
        }
        public Task<T?> ExecuteScalarAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            object value = typeof(T) == typeof(bool) ? Permission : typeof(T) == typeof(DateTime) ? DateTime.UtcNow : 100L;
            return Task.FromResult((T?)value);
        }
        public bool IsOpen => true;
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ChangeDatabaseAsync(string databaseName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
