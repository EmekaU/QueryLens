using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Data.Models;
using QueryLens.Desktop.Services;
using QueryLens.Desktop.ViewModels;
using QueryLens.History;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class HistoryTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("querylens-history");
    private readonly Clock _clock = new();
    private string FilePath => Path.Combine(_folder.FullName, "history.db");
    private HistoryStore Store() => new(FilePath, _clock);
    public void Dispose() => _folder.Delete(true);

    private CounterReading Reading(long executions, long cpu) => new(_clock.GetUtcNow().UtcDateTime,
        [new QueryCounter("5:0x1", "example", executions, cpu, cpu * 2, executions * 3, new DateTime(2000, 1, 1), "SELECT 'private'")],
        [new WaitStat("LCK_M_S", executions, executions * 10, 10, 0, false)], false);

    private HistoryReport ReadAll(HistoryStore store, bool mask = true) =>
        store.Read("s", _clock.GetUtcNow().AddHours(-23), _clock.GetUtcNow(), mask);

    [Fact]
    public void Totals_are_the_change_between_readings_and_survive_reopening()
    {
        var store = Store();
        store.AddSample("s", [FakeSession.SampleSession()], true);
        store.AddReading("s", Reading(100, 5000));
        Assert.Empty(ReadAll(store).Queries);
        _clock.Advance(TimeSpan.FromSeconds(10));
        store.AddSample("s", [FakeSession.SampleSession(wait: "LCK_M_S", blocker: 9)], true);
        store.AddReading("s", Reading(140, 7000));

        var report = ReadAll(Store());
        var query = Assert.Single(report.Queries);
        Assert.Equal(40, query.Executions);
        Assert.Equal(2000, query.CpuMicroseconds);
        Assert.Equal(400, Assert.Single(report.Waits).Milliseconds);
        Assert.Empty(ReadAll(store).Unrecorded);
    }

    [Fact]
    public void A_statement_still_on_its_first_run_at_a_reading_is_counted_once_it_finishes()
    {
        var store = Store();
        CounterReading Empty() => new(_clock.GetUtcNow().UtcDateTime, [], [], true);
        store.AddReading("s", Empty());
        _clock.Advance(TimeSpan.FromSeconds(60));
        var compiled = _clock.GetUtcNow().UtcDateTime.AddSeconds(-2);
        store.AddReading("s", Empty());
        _clock.Advance(TimeSpan.FromSeconds(60));
        store.AddReading("s", new(_clock.GetUtcNow().UtcDateTime,
            [new QueryCounter("5:0x2", "example", 8, 100, 200, 30, compiled, "SELECT ?")], [], true));

        Assert.Equal(8, Assert.Single(ReadAll(store).Queries).Executions);
    }

    [Fact]
    public void Time_without_recording_is_a_gap_and_its_work_is_kept_apart()
    {
        var store = Store();
        store.AddSample("s", [], true);
        store.AddReading("s", Reading(100, 5000));
        _clock.Advance(TimeSpan.FromHours(1));
        store.AddSample("s", [], true);
        store.AddReading("s", Reading(160, 9000));

        var report = ReadAll(store);
        Assert.Empty(report.Queries);
        Assert.Equal(60, Assert.Single(report.Unrecorded).Executions);
        Assert.Contains(report.Gaps, g => g.To - g.From == TimeSpan.FromHours(1));
        Assert.Equal(_clock.GetUtcNow(), Store().LastRecorded("s"));
    }

    [Fact]
    public void Unmasked_text_is_masked_on_reading_when_masking_is_on()
    {
        var store = Store();
        store.AddReading("s", Reading(1, 1));
        _clock.Advance(TimeSpan.FromSeconds(60));
        store.AddReading("s", Reading(2, 2));
        Assert.Contains("private", Assert.Single(ReadAll(store, mask: false).Queries).SqlText);
        Assert.DoesNotContain("private", Assert.Single(ReadAll(store).Queries).SqlText);
    }

    [Fact]
    public void Data_older_than_a_day_is_removed()
    {
        var store = Store();
        store.AddSample("s", [FakeSession.SampleSession()], false);
        store.AddReading("s", Reading(1, 1));
        _clock.Advance(TimeSpan.FromSeconds(60));
        store.AddReading("s", Reading(2, 2));
        _clock.Advance(TimeSpan.FromHours(25));
        store.Prune();
        Assert.Null(store.LastRecorded("s"));
        Assert.Null(store.LastReadingServerTime("s"));
        var report = ReadAll(store, mask: false);
        Assert.Empty(report.Queries);
        Assert.Empty(report.Requests);
    }

    [Fact]
    public async Task Recorder_samples_only_while_enabled()
    {
        var session = new FakeSession();
        var enabled = false;
        var recorder = new HistoryRecorder(session, Store(), "s", () => enabled, NullLogger.Instance, _clock);
        var token = TestContext.Current.CancellationToken;
        await recorder.TickAsync(token);
        Assert.False(File.Exists(FilePath));
        enabled = true;
        await recorder.TickAsync(token);
        Assert.Equal(2, ReadAll(Store()).Requests.Count);
    }

    [Fact]
    public async Task Overview_counts_all_requests_across_the_hour_even_when_details_are_capped()
    {
        var store = Store();
        var from = _clock.GetUtcNow().AddHours(-1);
        _clock.Advance(TimeSpan.FromMinutes(-59));
        for (var bucket = 0; bucket < 30; bucket++)
        {
            var blocked = bucket % 5 + 1;
            var rows = Enumerable.Range(0, 20 + bucket).Select(i =>
                FakeSession.SampleSession(id: bucket * 100 + i + 1,
                    wait: i < blocked ? "LCK_M_S" : null, blocker: i < blocked ? 9999 : null)
                    with { StartTime = _clock.GetUtcNow().UtcDateTime }).ToArray();
            store.AddSample("localhost:14333", rows, true);
            _clock.Advance(TimeSpan.FromSeconds(5));
            // Seeing the same requests again must not double the count.
            store.AddSample("localhost:14333", rows, true);
            _clock.Advance(TimeSpan.FromSeconds(bucket < 29 ? 115 : 55));
        }

        var details = store.Read("localhost:14333", from, _clock.GetUtcNow(), true);
        Assert.True(details.IsLimited);
        Assert.Equal(500, details.Requests.Count);
        var buckets = store.ReadTimeline("localhost:14333", from);
        Assert.Equal(1035, buckets.Sum(b => b.Requests));
        Assert.Equal(30, buckets.Count);
        for (var i = 0; i < 30; i++)
        {
            Assert.Equal(20 + i, buckets[i].Requests);
            Assert.Equal(i % 5 + 1, buckets[i].Blocked);
            Assert.True(buckets[i].IsRecorded);
        }

        // Exercise the actual Overview path, not just the SQLite aggregation.
        var settings = new SettingsStore();
        settings.Update(new AppSettings { RecordHistory = false });
        var vm = new MainWindowViewModel(new FakeFactory(new FakeSession()), NullLogger.Instance, settings, store);
        (vm.Connection.Host, vm.Connection.Port, vm.Connection.Database, vm.Connection.Username, vm.Connection.Password) =
            ("localhost", "14333", "example", "user", "test-only");
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            await vm.Overview.OverviewLoad;
            Assert.Equal(30, vm.Overview.Timeline.Count);
            for (var i = 0; i < 30; i++)
            {
                var bar = vm.Overview.Timeline[i];
                var blocked = i % 5 + 1;
                Assert.True(bar.IsRecorded);
                Assert.Contains($": {20 + i} requests seen, {blocked} blocked", bar.Tip);
                Assert.Equal((20 + i - blocked) * 56d / 49, bar.ActiveHeight, 8);
                Assert.Equal(blocked * 56d / 49, bar.BlockedHeight, 8);
            }
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Fact]
    public void Timeline_preserves_bucket_boundaries_and_server_isolation()
    {
        var store = Store();
        var from = _clock.GetUtcNow();
        var request = FakeSession.SampleSession();
        store.AddSample("s", [request], true);
        _clock.Advance(TimeSpan.FromMinutes(2));
        store.AddSample("s", [request, FakeSession.SampleSession(52)], true);
        store.AddSample("other-server", [FakeSession.SampleSession(53)], true);

        var buckets = store.ReadTimeline("s", from);
        Assert.Equal(1, buckets[0].Requests); // The request first seen at 02:00 belongs to the next bucket.
        Assert.Equal(2, buckets[1].Requests); // A request last seen at 02:00 overlaps that bucket too.
        Assert.All(buckets.Skip(2), b => { Assert.Equal(0, b.Requests); Assert.False(b.IsRecorded); });
    }

    [Fact]
    public void Timeline_without_a_file_returns_thirty_empty_buckets_without_creating_storage()
    {
        var buckets = Store().ReadTimeline("s", _clock.GetUtcNow().AddHours(-1));
        Assert.Equal(30, buckets.Count);
        Assert.All(buckets, b =>
        {
            Assert.Equal(TimeSpan.FromMinutes(2), b.To - b.From);
            Assert.Equal(0, b.Requests);
            Assert.Equal(0, b.Blocked);
            Assert.False(b.IsRecorded);
        });
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public async Task Server_waits_say_how_much_of_the_range_was_recorded_and_keep_up()
    {
        var store = Store();
        var at = new DateTime(2026, 1, 1, 12, 0, 0);
        CounterReading Reading(long ms, int minute) => new(at.AddMinutes(minute), [], [new("LCK_M_X", 1 + ms / 100, ms, 0, 0, false)], true);
        _clock.Advance(TimeSpan.FromMinutes(-3));
        store.AddReading("localhost:14333", Reading(100, 0));
        _clock.Advance(TimeSpan.FromMinutes(1));
        store.AddReading("localhost:14333", Reading(1100, 1));

        var settings = new SettingsStore();
        settings.Update(new AppSettings { RecordHistory = false });
        var vm = new MainWindowViewModel(new FakeFactory(new FakeSession()), NullLogger.Instance, settings, store);
        (vm.Connection.Host, vm.Connection.Port, vm.Connection.Database, vm.Connection.Username, vm.Connection.Password) =
            ("localhost", "14333", "example", "user", "test-only");
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            vm.Queries.TabIndex = QueriesViewModel.WaitsTab;
            vm.Queries.RangeIndex = 2;
            await vm.Queries.Load;
            Assert.StartsWith("Only 1 min of this range was recorded", vm.Queries.WaitsNote);
            Assert.Equal(1000, Assert.Single(vm.Queries.Waits).Milliseconds);

            _clock.Advance(TimeSpan.FromMinutes(1));
            store.AddReading("localhost:14333", Reading(1600, 2));
            vm.Queries.Tick();
            await vm.Queries.WaitsLoad;
            Assert.StartsWith("Only 2 min of this range was recorded", vm.Queries.WaitsNote);
            Assert.Equal(1500, Assert.Single(vm.Queries.Waits).Milliseconds);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Theory]
    // runs in one minute, microseconds each, expected
    [InlineData(900, 2_000, true)]
    [InlineData(900, 50_000, false)]
    [InlineData(100, 2_000, false)]
    public async Task Fast_queries_run_very_often_are_marked_chatty(int runs, int microsecondsEach, bool chatty)
    {
        var store = Store();
        var at = new DateTime(2026, 1, 1, 12, 0, 0);
        CounterReading Reading(long executions, int minute) => new(at.AddMinutes(minute),
            [new("1:a", "example", executions, 0, executions * microsecondsEach, executions, at.AddHours(-1), "SELECT ?")], [], true);
        // The screen reads up to the real time, so the readings are placed just before it.
        _clock.Advance(TimeSpan.FromMinutes(-2));
        store.AddSample("localhost:14333", [], true);
        store.AddReading("localhost:14333", Reading(10, 0));
        _clock.Advance(TimeSpan.FromMinutes(1));
        store.AddReading("localhost:14333", Reading(10 + runs, 1));

        var query = Assert.Single(store.Read("localhost:14333", _clock.GetUtcNow().AddHours(-1), _clock.GetUtcNow(), true).Queries);
        Assert.Equal(runs, query.PeakPerMinute, 1);

        var settings = new SettingsStore();
        settings.Update(new AppSettings { RecordHistory = false });
        var vm = new MainWindowViewModel(new FakeFactory(new FakeSession()), NullLogger.Instance, settings, store);
        (vm.Connection.Host, vm.Connection.Port, vm.Connection.Database, vm.Connection.Username, vm.Connection.Password) =
            ("localhost", "14333", "example", "user", "test-only");
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.Queries.RangeIndex = 2;
            vm.PageIndex = 2;
            await vm.Queries.Load;
            var row = Assert.Single(vm.Queries.Rows, r => r.Statement == "1:a");
            Assert.Equal(chatty, row.IsChatty);
        }
        finally { await vm.ShutdownAsync(); }
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
