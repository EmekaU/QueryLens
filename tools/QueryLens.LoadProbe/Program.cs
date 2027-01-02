using System.Diagnostics;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using QueryLens.Data.Models;
using QueryLens.Data.SqlServer;
using QueryLens.Data.SqlServer.Queries;
using QueryLens.Desktop.Services;

// Deliberately restricted to the disposable localhost PerformanceLab database.
if (args.Length != 2 || args[0] != "--disposable-lab" ||
    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("QUERYLENS_TEST_PASSWORD")))
{
    Console.Error.WriteLine("Set QUERYLENS_TEST_PASSWORD, then run: --disposable-lab <report.json>. Optional QUERYLENS_TEST_PORT (default 14333).");
    return 2;
}
var output = Path.GetFullPath(args[1]);
if (File.Exists(output)) { Console.Error.WriteLine("Choose a new report path; existing reports are not overwritten."); return 2; }
const int workers = 4, rounds = 8, warmupSeconds = 10;
var info = new DbConnectionInfo
{
    Host = "localhost", Port = int.Parse(Environment.GetEnvironmentVariable("QUERYLENS_TEST_PORT") ?? "14333"),
    DatabaseName = "PerformanceLab", Username = "sa", Password = Environment.GetEnvironmentVariable("QUERYLENS_TEST_PASSWORD")!,
    TrustServerCertificate = true
};
var builder = new SqlConnectionStringBuilder
{
    DataSource = $"localhost,{info.Port}", InitialCatalog = info.DatabaseName,
    UserID = info.Username, Password = info.Password, Encrypt = true, TrustServerCertificate = true,
    ApplicationName = "QueryLens.LoadProbe", Pooling = false, ConnectTimeout = 10
};
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; deadline.Cancel(); };
var token = deadline.Token;
await using var adapter = new SqlServerAdapter(info);
await adapter.ConnectAsync(token);
var sessionId = await adapter.ExecuteScalarAsync<int>("SELECT @@SPID;", cancellationToken: token);
await using var observer = new SqlConnection(builder.ConnectionString);
await observer.OpenAsync(token);
var orderCount = await observer.ExecuteScalarAsync<int>(new CommandDefinition(
    "SELECT OrderCount FROM dbo.LabMetadata;", cancellationToken: token));
if (orderCount < 1) throw new InvalidOperationException("Expected seeded disposable PerformanceLab.");
using var session = new SqlServerDiagnosticsSession(new ServerQueries(adapter), new ActivityQueries(adapter),
    new PerformanceQueries(adapter), new StorageQueries(adapter), new IndexQueries(adapter), new TraceQueries(adapter), TimeProvider.System);
var overview = await session.InspectAsync(token);
if (!overview.CanMonitor) throw new InvalidOperationException("Monitoring permission is required.");
var rows = new List<Measurement>();
long completed = 0;
var errors = 0;
using var stormStop = CancellationTokenSource.CreateLinkedTokenSource(token);
var started = DateTimeOffset.UtcNow;
var storm = Enumerable.Range(0, workers).Select(StormAsync).ToArray();
try
{
    await Task.Delay(TimeSpan.FromSeconds(warmupSeconds), token);
    if (Interlocked.Read(ref completed) == 0 || Volatile.Read(ref errors) != 0)
        throw new InvalidOperationException("Query storm did not start successfully.");
    DateTime? since = null;
    // First recording reads the cache baseline; subsequent recordings read incremental counters.
    await MeasureAsync("counters-baseline", -1, async () => { var r = await session.GetCountersAsync(null, token); since = r.ServerTime; return r.Queries.Count; });
    for (var i = 0; i < rounds; i++)
    {
        // Rotate order so the same collector is not always first.
        for (var j = 0; j < 3; j++)
        {
            switch ((i + j) % 3)
            {
                case 0:
                    await MeasureAsync("live", i, async () => (await session.GetLiveAsync(true, token)).Sessions.Count);
                    break;
                case 1:
                    await MeasureAsync("counters-incremental", i, async () => { var r = await session.GetCountersAsync(since, token); since = r.ServerTime; return r.Queries.Count; });
                    break;
                default:
                    await MeasureAsync("plan-cache", i, async () => (await session.GetWorkloadAsync(true, token)).Queries.Count);
                    break;
            }
        }
        await Task.Delay(250, token);
    }
}
finally
{
    stormStop.Cancel();
    await Task.WhenAll(storm);
    var elapsed = DateTimeOffset.UtcNow - started;
    var report = new
    {
        StartedUtc = started, SqlServerVersion = overview.Server.Version,
        ClientRuntime = Environment.Version.ToString(), Workers = workers, Rounds = rounds, WarmupSeconds = warmupSeconds,
        StatementVariantsPerWorker = 32, MaskSql = true, ActivityLimit = 500, TopQueriesPerRanking = 20,
        StormElapsedSeconds = elapsed.TotalSeconds, StormCompleted = completed, StormErrors = errors,
        StormQueriesPerSecond = completed / elapsed.TotalSeconds,
        Method = "Client wall time includes network, mapping and masking. SQL CPU ms, logical reads (8 KiB pages) and physical reads are deltas of sys.dm_exec_sessions on the collector connection, read by a separate observer. Cache bypassed for live/plan-cache. CPU resolution is 1 ms. No cache clearing. Forced sampling is intentionally faster than production polling. No SQL text or credentials recorded.",
        Measurements = rows,
        Summary = rows.Where(r => r.Error is null).GroupBy(r => r.Collector).Select(g => new
        {
            Collector = g.Key, Samples = g.Count(), MeanDurationMs = g.Average(r => r.DurationMs),
            P95DurationMs = g.OrderBy(r => r.DurationMs).ElementAt((int)Math.Ceiling(g.Count() * .95) - 1).DurationMs,
            MeanCpuMs = g.Average(r => r.CpuMs), MeanLogicalReads = g.Average(r => r.LogicalReads),
            MeanPhysicalReads = g.Average(r => r.PhysicalReads)
        }).ToArray()
    };
    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    await File.WriteAllTextAsync(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Report: {output}; storm completed {completed} queries, {errors} failures.");
}
return errors == 0 && rows.Count == rounds * 3 + 1 && rows.All(r => r.Error is null) ? 0 : 1;

async Task<Counters> ReadCountersAsync() => await observer.QuerySingleAsync<Counters>(new CommandDefinition("""
    SELECT CAST(cpu_time AS bigint) AS CpuMs, logical_reads AS LogicalReads, reads AS PhysicalReads
    FROM sys.dm_exec_sessions WHERE session_id = @sessionId;
    """, new { sessionId }, commandTimeout: 10, cancellationToken: token));

async Task MeasureAsync(string collector, int round, Func<Task<int>> collect)
{
    var before = await ReadCountersAsync();
    var at = DateTimeOffset.UtcNow;
    var timer = Stopwatch.StartNew();
    int count = 0;
    string? error = null;
    try { count = await collect(); }
    catch (Exception e) when (!token.IsCancellationRequested) { error = e.GetType().Name; }
    timer.Stop();
    var after = await ReadCountersAsync();
    var row = new Measurement(collector, round, at, timer.Elapsed.TotalMilliseconds,
        after.CpuMs - before.CpuMs, after.LogicalReads - before.LogicalReads,
        after.PhysicalReads - before.PhysicalReads, count, error);
    rows.Add(row);
    Console.WriteLine($"{collector}: {row.DurationMs:F1} ms wall, {row.CpuMs} ms SQL CPU, {row.LogicalReads} logical reads; {error ?? "OK"}");
}

async Task StormAsync(int worker)
{
    try
    {
        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync(stormStop.Token);
        var iteration = 0;
        while (!stormStop.IsCancellationRequested)
        {
            // Fixed, synthetic SQL only: 128 cached variants total; bounded ranges and MAXDOP 1.
            var variant = iteration++ % 32;
            var sql = $"SELECT /* loadprobe:{worker}:{variant} */ SUM(Quantity * UnitPrice) FROM dbo.OrderLines WHERE OrderId BETWEEN @first AND @first + 500 OPTION (MAXDOP 1);";
            await connection.ExecuteScalarAsync<decimal?>(new CommandDefinition(sql,
                new { first = 1 + (iteration * 997L + worker * 1009L) % orderCount },
                commandTimeout: 15, cancellationToken: stormStop.Token));
            Interlocked.Increment(ref completed);
        }
    }
    catch (Exception) when (stormStop.IsCancellationRequested) { }
    catch (Exception) { Interlocked.Increment(ref errors); }
}

internal sealed record Counters(long CpuMs, long LogicalReads, long PhysicalReads);
internal sealed record Measurement(string Collector, int Round, DateTimeOffset AtUtc, double DurationMs,
    long CpuMs, long LogicalReads, long PhysicalReads, int Rows, string? Error);
