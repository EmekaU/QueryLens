using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Data.Models;
using QueryLens.Desktop.Services;
using QueryLens.Desktop.ViewModels;
using QueryLens.History;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class NPlusOneTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("querylens-nplusone");
    private string FilePath => Path.Combine(_folder.FullName, "history.db");
    public void Dispose() => _folder.Delete(true);

    private static StatementReading Row(long reading, string statement, long runs, long returned, long microseconds = 1_000, string database = "shop") =>
        new() { Reading = reading, Statement = statement, DatabaseName = database, Executions = runs, Returned = returned, Duration = runs * microseconds };

    private static IReadOnlyList<NPlusOneDetector.Pair> Find(params StatementReading[] rows) => NPlusOneDetector.Find(rows, new());

    [Fact]
    public void Pairs_the_repeated_query_with_the_list_that_matches_best()
    {
        var found = Find(
            Row(1, "list", 2, 200, 5_000), Row(1, "other-list", 1, 170), Row(1, "detail", 200, 200),
            Row(2, "list", 3, 300, 5_000), Row(2, "other-list", 1, 40), Row(2, "detail", 290, 290));

        var pair = Assert.Single(found);
        Assert.Equal(("detail", "list", 2, 490L, 5L, 500L), (pair.Child, pair.Parent, pair.Readings, pair.ChildRuns, pair.ParentRuns, pair.ParentRows));
    }

    [Theory]
    // parent runs, parent rows, child runs, child rows, child microseconds, parent database
    [InlineData(1, 100, 900, 900, 1_000, "shop")] // busy, but no list explains it
    [InlineData(100, 100, 100, 100, 1_000, "shop")] // two queries that run together
    [InlineData(1, 100, 100, 100, 3_000_001, "shop")] // over 3 s each, a different problem
    [InlineData(1, 100, 100, 100, 1_000, "elsewhere")] // another database
    public void Leaves_alone_what_does_not_fit(long parentRuns, long parentRows, long runs, long returned, long microseconds, string database) =>
        Assert.Empty(Find(
            Row(1, "list", parentRuns, parentRows, database: database), Row(1, "detail", runs, returned, microseconds),
            Row(2, "list", parentRuns, parentRows, database: database), Row(2, "detail", runs, returned, microseconds)));

    [Fact]
    public void Many_lists_of_the_same_size_do_not_crowd_out_the_match_or_slow_it_down()
    {
        var rows = new List<StatementReading>();
        for (var reading = 1; reading <= 2; reading++)
        {
            rows.Add(Row(reading, "list", 1, 100));
            rows.Add(Row(reading, "detail", 100, 100));
            rows.AddRange(Enumerable.Range(0, 20_000).Select(i => Row(reading, $"other{i}", 1, 5_000 + i)));
        }
        var found = NPlusOneDetector.Find(rows, new());
        Assert.Equal("list", Assert.Single(found, p => p.Child == "detail").Parent);
    }

    [Fact]
    public void A_lookup_returning_many_rows_still_counts() =>
        Assert.Single(Find(
            Row(1, "list", 1, 100), Row(1, "detail", 100, 50_000),
            Row(2, "list", 1, 100), Row(2, "detail", 100, 50_000)));

    [Fact]
    public void A_lookup_taking_three_seconds_still_counts() =>
        Assert.Single(Find(
            Row(1, "list", 1, 100), Row(1, "detail", 100, 100, 3_000_000),
            Row(2, "list", 1, 100), Row(2, "detail", 100, 100, 3_000_000)));

    [Fact]
    public void One_reading_is_not_enough_unless_the_limit_says_so()
    {
        StatementReading[] once = [Row(1, "list", 1, 100), Row(1, "detail", 100, 100)];
        Assert.Empty(Find(once));
        Assert.Single(NPlusOneDetector.Find(once, new(MinimumReadings: 1)));
    }

    [Fact]
    public void A_history_file_from_before_rows_were_kept_is_upgraded_and_finds_the_pair()
    {
        using (var db = new SqliteConnection($"Data Source={FilePath};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                CREATE TABLE counters (server TEXT, statement TEXT, seen INTEGER, executions INTEGER,
                    cpu INTEGER, duration INTEGER, reads INTEGER, PRIMARY KEY (server, statement));
                CREATE TABLE queries (server TEXT, start INTEGER, last INTEGER, gap INTEGER, statement TEXT,
                    db TEXT, executions INTEGER, cpu INTEGER, duration INTEGER, reads INTEGER, sql TEXT, masked INTEGER);
                """;
            command.ExecuteNonQuery();
        }
        var clock = new ManualClock();
        var store = new HistoryStore(FilePath, clock);
        var created = new DateTime(2026, 1, 1, 9, 0, 0);
        void Read(int minute)
        {
            QueryCounter Counter(string key, long runs, long rows, string sql) =>
                new(key, "shop", runs, 0, runs * 1_000, runs, created, sql, rows);
            store.AddReading("s", new(created.AddHours(3).AddMinutes(minute),
                [Counter("list", 1 + minute, 100 + 100 * minute, "SELECT Id FROM dbo.Orders"),
                 Counter("detail", 5 + 100 * minute, 5 + 100 * minute, "SELECT ? FROM dbo.Lines")], [], true));
            clock.Advance(TimeSpan.FromMinutes(1));
        }
        Read(0); Read(1); Read(2);

        var report = store.Read("s", clock.GetUtcNow().AddHours(-1), clock.GetUtcNow(), true);
        var found = Assert.Single(report.NPlusOnes);
        Assert.Equal("SELECT ? FROM dbo.Lines", found.ChildSql);
        Assert.Equal("SELECT Id FROM dbo.Orders", found.ParentSql);
        Assert.Equal((2, 200L, 200L), (found.Readings, found.ChildRuns, found.ParentRows));
    }

    [Fact]
    public async Task The_query_lists_flag_a_repeated_query_without_opening_it()
    {
        var clock = new ManualClock();
        var store = new HistoryStore(FilePath, clock);
        var created = new DateTime(2026, 1, 1, 9, 0, 0);
        for (var minute = 0; minute < 3; minute++)
        {
            QueryCounter Counter(string hash, long runs, long rows) =>
                new($"5:{hash}", "example", runs, 0, runs * 1_000, runs, created, "SELECT ?", rows);
            store.AddReading("localhost:14333", new(created.AddHours(3).AddMinutes(minute),
                [Counter("0x9999", 1 + minute, 100 + 100 * minute), Counter("0x1234", 5 + 100 * minute, 5 + 100 * minute)], [], true));
            clock.Advance(TimeSpan.FromMinutes(1));
        }
        var settings = new SettingsStore();
        settings.Update(new AppSettings { RecordHistory = false });
        var vm = new MainWindowViewModel(new FakeFactory(new FakeSession()), NullLogger.Instance, settings, store);
        (vm.Connection.Host, vm.Connection.Port, vm.Connection.Database, vm.Connection.Username, vm.Connection.Password) =
            ("localhost", "14333", "example", "user", "test-only");
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            await vm.Queries.Load;
            // The sample cached query has hash 0x1234.
            var row = Assert.Single(vm.Queries.Rows);
            Assert.Equal("N+1?", row.Flag);
            vm.Queries.Selected = row;
            Assert.Contains("inside a loop", vm.Queries.PatternSummary);
            Assert.Contains("Then this ran", vm.Queries.PatternText);
            vm.Settings.NPlusOneReadings = 5;
            await vm.Queries.Load;
            Assert.All(vm.Queries.Rows, q => Assert.Equal("", q.Flag));
        }
        finally { await vm.ShutdownAsync(); }
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow.AddMinutes(-10);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
