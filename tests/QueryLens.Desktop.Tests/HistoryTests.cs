using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Data.Models;
using QueryLens.Desktop.Services;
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

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
