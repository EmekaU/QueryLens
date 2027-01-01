using Microsoft.Extensions.Logging;
using QueryLens.Data.Models;
using QueryLens.Data.SqlServer;
using QueryLens.Data.SqlServer.Queries;
using QueryLens.Logging;
using Xunit;

namespace QueryLens.Data.Tests;

public class SqlServerTests
{
    private static async Task<SqlServerAdapter> ConnectAsync(ILogger? logger = null)
    {
        var adapter = new SqlServerAdapter(new DbConnectionInfo
        {
            Host = "localhost",
            Port = int.Parse(Environment.GetEnvironmentVariable("QUERYLENS_TEST_PORT") ?? "1433"),
            DatabaseName = "master",
            Username = "sa",
            Password = Environment.GetEnvironmentVariable("QUERYLENS_TEST_PASSWORD")!,
            TrustServerCertificate = true
        }, logger);
        await adapter.ConnectAsync();
        return adapter;
    }

    [SqlServerFact]
    public async Task Failed_query_is_logged_without_its_text_or_values()
    {
        var directory = Directory.CreateTempSubdirectory("querylens-log-").FullName;
        try
        {
            await using var adapter = await ConnectAsync(new QueryLensLogger(directory, SqlErrorDetails.Describe));

            await Assert.ThrowsAnyAsync<Exception>(
                () => adapter.QueryAsync<int>("SELECT CAST('secretvalue' AS int) AS secretcolumn;"));

            var written = File.ReadAllText(Assert.Single(Directory.GetFiles(directory)));
            Assert.Contains("Query (unnamed) failed", written);
            Assert.Contains("Number=245", written);
            Assert.DoesNotContain("secret", written);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [SqlServerFact]
    public async Task A_query_still_running_at_a_reading_is_in_the_next_one()
    {
        await using var blocker = await ConnectAsync();
        await using var runner = await ConnectAsync();
        await using var reader = await ConnectAsync();
        var queries = new PerformanceQueries(reader, maskSqlText: false);
        var table = $"##slow_{Guid.NewGuid():N}";
        await blocker.ExecuteScalarAsync<int>($"CREATE TABLE {table} (Id int); INSERT {table} VALUES (1); SELECT 1");
        await blocker.ExecuteScalarAsync<int>($"BEGIN TRAN; UPDATE {table} SET Id = 2; SELECT 1");

        var running = runner.ExecuteScalarAsync<int>($"SELECT Id FROM {table} WITH (READCOMMITTEDLOCK)");
        await Task.Delay(2000);
        Assert.False(running.IsCompleted);
        // The previous reading: it starts after the query did, and before it finished.
        var since = await queries.GetServerTimeAsync();
        await blocker.ExecuteScalarAsync<int>("ROLLBACK; SELECT 1");
        await running;

        var counters = await queries.GetQueryCountersAsync(since);
        Assert.Contains(counters, c => c.SqlText?.Contains(table) == true && c.SqlText.Contains("READCOMMITTEDLOCK"));
    }

    [SqlServerFact]
    public async Task Dropped_connection_can_be_opened_again()
    {
        await using var adapter = await ConnectAsync();
        await using var killer = await ConnectAsync();
        var id = await adapter.ExecuteScalarAsync<short>("SELECT @@SPID");

        // Killed while a command is running: the driver can silently recover an idle session, but not this.
        var running = adapter.ExecuteScalarAsync<int>("WAITFOR DELAY '00:00:10'; SELECT 1");
        await Task.Delay(500);
        await killer.ExecuteScalarAsync<int>($"KILL {id}");
        await Assert.ThrowsAnyAsync<Exception>(() => running);
        Assert.False(adapter.IsOpen);

        await adapter.ConnectAsync();
        Assert.True(adapter.IsOpen);
        Assert.Equal(1, await adapter.ExecuteScalarAsync<int>("SELECT 1"));
    }

    [SqlServerFact]
    public async Task Every_query_runs_and_maps()
    {
        await using var adapter = await ConnectAsync();
        var server = new ServerQueries(adapter);
        var storage = new StorageQueries(adapter);
        var activity = new ActivityQueries(adapter);
        var indexes = new IndexQueries(adapter);
        var performance = new PerformanceQueries(adapter);

        await server.GetServerInfoAsync();
        await server.GetUptimeAsync();
        await server.GetDatabasesAsync();
        await storage.GetDatabaseSizesAsync();
        await storage.GetVolumesAsync();
        await storage.GetCurrentDatabaseFilesAsync();
        await storage.GetCurrentDatabaseTableSizesAsync();
        await activity.CanViewServerStateAsync();
        await activity.GetActiveSessionsAsync(includeIdle: true);
        await activity.GetDeadlocksAsync();
        await activity.GetDeadlocksAsync(fromUtc: DateTime.UtcNow.AddDays(-2), toUtc: DateTime.UtcNow);
        await activity.GetBlockingChainsAsync();
        await activity.GetOpenTransactionsAsync();
        await activity.GetOperationProgressAsync();
        await activity.GetTempDbUsageAsync();
        await indexes.GetMissingIndexesAsync();
        await indexes.GetUnusedIndexesAsync();
        await indexes.GetStatisticsHealthAsync();
        await performance.GetMemoryGrantsAsync();
        await performance.GetWaitStatsAsync();
        await performance.GetTopQueriesAsync();
        await performance.GetQueryCountersAsync(null);
        await performance.GetQueryCountersAsync(await performance.GetServerTimeAsync());
        await performance.GetServerSettingsAsync();
        await performance.GetCurrentDatabaseSettingsAsync();
        await performance.GetHardwareAsync();
        await performance.GetQueryStoreStatusAsync();
        await performance.GetQueryHistoryAsync(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now);
    }

    [SqlServerFact]
    public async Task Query_history_returns_only_what_ran_in_the_range()
    {
        await using var adapter = await ConnectAsync();
        var database = $"history_{Guid.NewGuid():N}";
        await adapter.QueryAsync<int>(
            $"CREATE DATABASE {database}; ALTER DATABASE {database} SET QUERY_STORE = ON (QUERY_CAPTURE_MODE = ALL);");
        try
        {
            await adapter.ChangeDatabaseAsync(database);
            await adapter.QueryAsync<int>("SELECT COUNT(*) AS history_marker FROM sys.objects;");
            await adapter.QueryAsync<int>("EXEC sys.sp_query_store_flush_db;");
            var performance = new PerformanceQueries(adapter);
            var now = DateTimeOffset.Now;

            var recent = await performance.GetQueryHistoryAsync(now.AddHours(-1), now.AddMinutes(1));
            var earlier = await performance.GetQueryHistoryAsync(now.AddDays(-3), now.AddDays(-2));

            var found = Assert.Single(recent, q => q.SqlText.Contains("history_marker"));
            Assert.True(found.TotalLogicalReads > 0);
            Assert.True(found.CoveredFrom <= now);
            Assert.Empty(earlier);
        }
        finally
        {
            await adapter.ChangeDatabaseAsync("master");
            await adapter.QueryAsync<int>($"ALTER DATABASE {database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {database};");
        }
    }

    [SqlServerFact]
    public async Task Same_statement_in_two_databases_stays_separate()
    {
        await using var adapter = await ConnectAsync();
        var marker = $"marker_{Guid.NewGuid():N}";
        foreach (var database in new[] { "master", "tempdb" })
        {
            await adapter.ChangeDatabaseAsync(database);
            await adapter.QueryAsync<int>($"SELECT COUNT(*) AS {marker} FROM sys.objects;");
        }

        var queries = await new PerformanceQueries(adapter).GetTopQueriesAsync(top: 100_000);

        var matches = queries.Where(q => q.SqlText?.Contains(marker) == true).ToList();
        Assert.Equal(["master", "tempdb"], matches.Select(q => q.DatabaseName).Order());
    }

    [SqlServerFact]
    public async Task Procedure_call_is_masked_unless_masking_is_off()
    {
        await using var caller = await ConnectAsync();
        await using var observer = await ConnectAsync();
        await caller.ChangeDatabaseAsync("tempdb");
        var procedure = $"dbo.wait_{Guid.NewGuid():N}";
        await caller.QueryAsync<int>($"CREATE PROCEDURE {procedure} @who varchar(20) AS WAITFOR DELAY '00:00:03';");
        var callerId = await caller.ExecuteScalarAsync<int>("SELECT CAST(@@SPID AS int);");
        var running = caller.QueryAsync<int>($"EXEC {procedure} @who = 'secret';");

        try
        {
            await Task.Delay(500);
            var shown = (await new ActivityQueries(observer, maskSqlText: false).GetActiveSessionsAsync())
                .Single(s => s.SessionId == callerId);
            var masked = (await new ActivityQueries(observer).GetActiveSessionsAsync())
                .Single(s => s.SessionId == callerId);

            Assert.Contains("@who = 'secret'", shown.SentText);
            Assert.Contains("@who = ?", masked.SentText);
            Assert.DoesNotContain("secret", masked.SentText);
        }
        finally
        {
            await running;
            await caller.QueryAsync<int>($"DROP PROCEDURE {procedure};");
        }
    }

    [SqlServerFact]
    public async Task Lock_wait_appears_in_the_live_views()
    {
        await using var blocker = await ConnectAsync();
        await using var waiter = await ConnectAsync();
        await using var observer = await ConnectAsync();
        var table = $"tempdb.dbo.lock_{Guid.NewGuid():N}";
        await observer.QueryAsync<int>($"CREATE TABLE {table} (id int); INSERT {table} VALUES (1);");
        var blockerId = await blocker.ExecuteScalarAsync<int>(
            $"BEGIN TRAN; UPDATE {table} SET id = 2; SELECT CAST(@@SPID AS int);");
        var waiterId = await waiter.ExecuteScalarAsync<int>("SELECT CAST(@@SPID AS int);");
        var waiting = waiter.QueryAsync<int>($"SELECT id FROM {table} WITH (READCOMMITTEDLOCK);");

        try
        {
            var activity = new ActivityQueries(observer);
            ActiveSession? session = null;
            for (var attempt = 0; attempt < 50 && session?.Reason != SlowReason.Lock; attempt++)
            {
                await Task.Delay(100);
                session = (await activity.GetActiveSessionsAsync()).FirstOrDefault(s => s.SessionId == waiterId);
            }

            Assert.Equal(SlowReason.Lock, session?.Reason);
            var chain = Assert.Single(
                await activity.GetBlockingChainsAsync(), n => n.Session.SessionId == blockerId);
            Assert.Equal(waiterId, Assert.Single(chain.Blocked).Session.SessionId);
            Assert.Contains(await activity.GetOpenTransactionsAsync(), t => t.SessionId == blockerId);
        }
        finally
        {
            await blocker.QueryAsync<int>("ROLLBACK;");
            await waiting;
            await observer.QueryAsync<int>($"DROP TABLE {table};");
        }
    }
}
