using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Desktop.Services;
using QueryLens.Desktop.ViewModels;
using QueryLens.History;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class HistoryCoverageTests
{
    [Fact]
    public void Coverage_requires_the_whole_range_and_merges_adjacent_intervals()
    {
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        Assert.False(HistoryCoverage.Covers([new(start, start)], start, start.AddHours(1)));
        Assert.False(HistoryCoverage.Covers([new(start, start.AddMinutes(20)), new(start.AddMinutes(21), start.AddHours(1))], start, start.AddHours(1)));
        Assert.True(HistoryCoverage.Covers([new(start, start.AddMinutes(30)), new(start.AddMinutes(30), start.AddHours(1))], start, start.AddHours(1)));
    }

    [Fact]
    public void A_recording_that_stops_just_short_of_now_still_covers_the_range()
    {
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        Assert.True(HistoryCoverage.CoversRange([new(start.AddSeconds(40), start.AddHours(1).AddSeconds(-65))], start, start.AddHours(1)));
        Assert.False(HistoryCoverage.CoversRange([new(start.AddMinutes(5), start.AddHours(1))], start, start.AddHours(1)));
    }

    [Fact]
    public void A_range_of_a_few_minutes_with_nothing_recorded_is_not_covered()
    {
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        Assert.False(HistoryCoverage.CoversRange([], start, start.AddMinutes(3)));
        Assert.True(HistoryCoverage.CoversRange([new(start, start.AddMinutes(3))], start, start.AddMinutes(3)));
    }

    [Fact]
    public async Task Partial_live_recording_does_not_prevent_Query_Store_supplementation()
    {
        var folder = Directory.CreateTempSubdirectory("ql-coverage");
        var store = new HistoryStore(Path.Combine(folder.FullName, "history.db"));
        store.AddSample("localhost:1433", [FakeSession.SampleSession()], true);
        var fake = new FakeSession();
        var settings = new SettingsStore();
        settings.Update(new AppSettings { RecordHistory = false });
        var vm = new MainWindowViewModel(new FakeFactory(fake), NullLogger.Instance, settings, store);
        vm.Connection.Username = "test"; vm.Connection.Password = "synthetic";
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.Queries.RangeIndex = 2;
            vm.PageIndex = 2;
            await vm.Queries.Load;
            Assert.True(fake.HistoryCalls > 0);
            Assert.Equal(2, vm.Queries.Rows.Count);
            Assert.True(vm.Queries.HasGaps);
            Assert.Contains("totals for other databases may be too low", vm.Queries.GapNotice);
        }
        finally { await vm.ShutdownAsync(); folder.Delete(true); }
    }

    [Fact]
    public void Source_merge_does_not_add_overlapping_totals_or_drop_other_databases()
    {
        QueryListRow Row(string database, string hash, long calls) => new(database, hash, "SELECT ?", calls, 1, 1, 1, null, new("test", [], "source"));
        var stored = Row("example", "0x1", 10);
        var localDuplicate = Row("example", "0x1", 3);
        var otherDatabase = Row("other", "0x1", 4);
        var localOnly = Row("example", "0x2", 5);
        var result = QueryHistoryMerge.Combine([stored], [localDuplicate, otherDatabase, localOnly], "example");
        Assert.Equal(3, result.Count);
        Assert.Equal(10, Assert.Single(result, r => r.Database == "example" && r.Hash == "0x1").Calls);
        Assert.Contains(result, r => r.Database == "other" && r.Calls == 4);
        Assert.Contains(result, r => r.Hash == "0x2" && r.Details.Note.Contains("part"));
    }
}
