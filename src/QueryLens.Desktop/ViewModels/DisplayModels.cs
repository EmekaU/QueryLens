using System.Globalization;
using QueryLens.Data.Models;
using QueryLens.History;

namespace QueryLens.Desktop.ViewModels;

public static class Display
{
    public static string Uptime(TimeSpan? uptime) => uptime is not { } up ? "unknown"
        : up.TotalDays < 1 ? Duration(Math.Floor(up.TotalMinutes) * 60_000)
        : $"{up.Days} day{(up.Days == 1 ? "" : "s")} {up.Hours} h";

    /// <summary>Picks the unit that keeps the number readable, from nanoseconds up to hours.</summary>
    public static string Duration(double milliseconds)
    {
        if (milliseconds <= 0) return "0 ms";
        if (milliseconds < 0.001) return $"{milliseconds * 1_000_000:0} ns";
        if (milliseconds < 1) return $"{milliseconds * 1000:0.#} µs";
        if (milliseconds < 999.5) return $"{milliseconds:0} ms";
        if (milliseconds < 59_995) return $"{milliseconds / 1000:0.##} s";
        var seconds = (long)Math.Round(milliseconds / 1000);
        if (seconds < 3600) return seconds % 60 == 0 ? $"{seconds / 60} min" : $"{seconds / 60} min {seconds % 60} s";
        var minutes = (long)Math.Round(seconds / 60d);
        return minutes % 60 == 0 ? $"{minutes / 60:N0} h" : $"{minutes / 60:N0} h {minutes % 60} min";
    }
    public static string Bytes(long? bytes) => bytes switch
    {
        null => "—",
        >= 1073741824 => $"{bytes / 1073741824d:N2} GiB",
        >= 1048576 => $"{bytes / 1048576d:N1} MiB",
        >= 1024 => $"{bytes / 1024d:N0} KiB",
        _ => $"{bytes:N0} B"
    };
    /// <summary>Keeps a decimal on small averages, where rounding would hide the difference.</summary>
    public static string Count(double value) => value.ToString(value < 100 && value != Math.Floor(value) ? "N1" : "N0");
    public static string Ratio(long total, long per) => per > 0 ? Count((double)total / per) : "—";
    public static string Preview(string? sql) => string.IsNullOrWhiteSpace(sql) ? "SQL text unavailable"
        : string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Truncate(160);
    private static string Truncate(this string text, int length) => text.Length > length ? text[..length] + "…" : text;
    public static string Reason(SlowReason reason) => reason switch
    {
        SlowReason.OnCpu => "Executing", SlowReason.WaitingForCpu => "Runnable / yielding",
        SlowReason.Lock => "Lock wait", SlowReason.MemoryGrant => "Workspace wait",
        SlowReason.Disk => "Page / I/O wait", SlowReason.LogWrite => "Log write wait",
        SlowReason.Parallelism => "Parallel coordination", SlowReason.Client => "Result delivery",
        SlowReason.Latch => "Latch wait", SlowReason.Idle => "Idle", _ => "Other wait"
    };
}

public sealed record Metric(string Label, string Value)
{
    public string Help => MetricHelp.For(Label);
}
public sealed record MetricGroup(string Title, IReadOnlyList<Metric> Items);
public sealed record Measurements(string Heading, IReadOnlyList<MetricGroup> Groups, string Note, string? QueryHash = null)
{
    public string? HeadingHelp => QueryHash is null ? null
        : "The query hash is SQL Server's fingerprint of a statement's shape. Statements that differ only in their values share it.";
}

public sealed record SessionRow(ActiveSession Source)
{
    public int Id => Source.SessionId;
    public string Database => Source.DatabaseName ?? "—";
    public string Application => Source.ProgramName ?? "—";
    public string State => Display.Reason(Source.Reason);
    public string Wait => string.IsNullOrEmpty(Source.WaitType) ? "—" : Source.WaitType;
    public string Reads => Source.Reads.ToString("N0");
    public string Elapsed => Source.ElapsedMilliseconds is { } ms ? Display.Duration(ms) : "Idle";
    public string Cpu => Display.Duration(Source.CpuMilliseconds);
    // Columns show formatted text, so they sort by these instead.
    public long? ElapsedValue => Source.ElapsedMilliseconds;
    public long CpuValue => Source.CpuMilliseconds;
    public long ReadsValue => Source.Reads;
    public int? BlockerValue => Source.BlockingSessionId;
    public string Blocker => Source.BlockingSessionId?.ToString(CultureInfo.InvariantCulture) ?? "—";
    public bool IsBlocked => Source.BlockingSessionId is not (null or 0);
    public bool NeedsAttention => Source.Reason is SlowReason.Lock or SlowReason.MemoryGrant or SlowReason.WaitingForCpu || Source.OpenTransactionCount > 0;
    public string Preview => Display.Preview(Source.SentText ?? Source.SqlText);
    public Measurements Details => new($"Session {Id} · {Database}",
    [
        new("Time", [new("Elapsed", Elapsed), new("CPU", Cpu), new("State", State), new("Wait type", Wait), new("Blocked by", Blocker)]),
        new("Work", [new("Physical reads", Source.Reads.ToString("N0")), new("Writes", Source.Writes.ToString("N0")),
            new("Parallelism (DOP)", Source.Dop?.ToString() ?? "—"), new("Open transactions", Source.OpenTransactionCount.ToString("N0"))]),
        new("Memory", [new("Requested", Display.Bytes(Source.RequestedMemoryBytes)), new("Granted", Display.Bytes(Source.GrantedMemoryBytes))]),
        new("Client", [new("Login", Source.LoginName ?? "—"), new("Application", Application), new("Status", Source.Status ?? "—")])
    ], "CPU and reads are request counters while active, session totals while idle. Parallel request counters can be incomplete.");
    // The headings are SQL comments, so what gets copied can still be run.
    public string Sql => (Source.SentText, Source.SqlText) switch
    {
        (null, null) => "-- SQL text unavailable",
        ({ } sent, null) => sent,
        (null, { } batch) => batch,
        ({ } sent, { } batch) when sent == batch => batch,
        ({ } sent, { } batch) => $"-- What the application sent\n{sent}\n\n-- The batch now running (up to 4,000 characters)\n{batch}"
    };
}

public sealed record QueryRow(QueryStat Source)
{
    public string Database => Source.DatabaseName ?? "Unknown database";
    public string Identity => Source.QueryHash;
    public string Preview => Display.Preview(Source.SqlText);
    public long Calls => Source.Executions;
    public string Cpu => Display.Duration(Source.TotalCpuMilliseconds);
    public string Average => Display.Duration(Source.Executions > 0 ? (double)Source.TotalDurationMilliseconds / Source.Executions : 0);
    public string AverageCpu => Display.Duration(Source.Executions > 0 ? (double)Source.TotalCpuMilliseconds / Source.Executions : 0);
    public string MemoryUsed => Display.Bytes(Source.TotalUsedMemoryBytes);
    public string Reads => Source.TotalLogicalReads.ToString("N0");
    public string Sql => Source.SqlText ?? "SQL text unavailable";
    private string PerCall(long total) => Source.Executions > 0 ? Display.Count((double)total / Source.Executions) : "—";
    public Measurements Details => new($"{Database} · Query hash {Identity}",
    [
        new("Per execution", [new("Average elapsed", Average),
            new("Average CPU", AverageCpu),
            new("Average page reads", PerCall(Source.TotalLogicalReads)),
            new("Rows per run", PerCall(Source.TotalRows)),
            new("Reads per row", Display.Ratio(Source.TotalLogicalReads, Source.TotalRows)),
            new("Worst elapsed", Display.Duration(Source.MaxDurationMilliseconds))]),
        new("Totals", [new("Executions", Calls.ToString("N0")), new("Total CPU", Cpu),
            new("Total elapsed", Display.Duration(Source.TotalDurationMilliseconds)), new("Page reads", Reads),
            new("Rows returned", Source.TotalRows.ToString("N0"))]),
        new("Memory & parallelism", [new("Granted (total)", Display.Bytes(Source.TotalGrantedMemoryBytes)),
            new("Used (total)", Display.Bytes(Source.TotalUsedMemoryBytes)),
            new("Spilled pages", Source.TotalSpilledPages.ToString("N0")), new("Highest DOP", Source.MaxDop.ToString())]),
        new("History", [new("Last run", DateTime.SpecifyKind(Source.LastExecutionUtc, DateTimeKind.Utc).ToLocalTime().ToString("d MMM HH:mm:ss"))])
    ], "Totals cover plans still in the cache, not the time since you connected. Averages are not percentiles.", Identity);
}

public sealed record TableRow(TableSize Source)
{
    public string Name => $"{Source.SchemaName}.{Source.TableName}";
    public long Rows => Source.Rows;
    public string Reserved => Display.Bytes(Source.ReservedBytes);
    public string Data => Display.Bytes(Source.DataBytes);
    public string Indexes => Display.Bytes(Source.IndexBytes);
    // Columns show formatted text, so they sort by these instead.
    public long ReservedValue => Source.ReservedBytes;
    public long DataValue => Source.DataBytes;
    public long IndexesValue => Source.IndexBytes;
}
public sealed record FileRow(DatabaseFile Source)
{
    public string Name => Source.Name;
    public string Type => Source.Type;
    public string Size => Display.Bytes(Source.SizeBytes);
    public string Used => Display.Bytes(Source.UsedBytes);
    // Columns show formatted text, so they sort by these instead.
    public long SizeValue => Source.SizeBytes;
    public long? UsedValue => Source.UsedBytes;
}
public sealed record IndexRow(MissingIndex Source, int Rank, string Overlap)
{
    public string Table => $"{Source.SchemaName}.{Source.TableName}";
    public string Equality => Source.EqualityColumns ?? "—";
    public string Range => Source.InequalityColumns ?? "—";
    public string Includes => Source.IncludedColumns ?? "—";
    public long Uses => Source.Seeks + Source.Scans;
    public double Impact => Source.ImpactPercent;

    /// <summary>Numbers the suggestions, best first, and points out those that share their key columns.</summary>
    public static IndexRow[] From(IReadOnlyList<MissingIndex> candidates)
    {
        static string Keys(MissingIndex i) => $"{i.SchemaName}.{i.TableName}|{i.EqualityColumns}|{i.InequalityColumns}";
        var ranked = candidates.OrderByDescending(c => c.Score).ToList();
        return ranked.Select((c, n) =>
        {
            var same = ranked.Select((other, m) => (other, rank: m + 1))
                .Where(o => o.rank != n + 1 && Keys(o.other) == Keys(c)).Select(o => $"#{o.rank}").ToList();
            return new IndexRow(c, n + 1, same.Count == 0 ? "" : $"Same keys as {string.Join(", ", same)}");
        }).ToArray();
    }
}
public sealed record StatisticRow(StatisticsHealth Source)
{
    public string Table => $"{Source.SchemaName}.{Source.TableName}";
    public string Name => Source.StatisticsName;
    public long? Modified => Source.RowsModified;
    public long? Rows => Source.Rows;
    public double? Sampled => Source.Rows is > 0 && Source.RowsSampled is { } sampled ? (double)sampled / Source.Rows.Value : null;
    public DateTime? Updated => Source.LastUpdatedUtc is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc).ToLocalTime() : null;
}
public sealed record HistoryRow(QueryHistory Source)
{
    public long Id => Source.QueryId;
    public long Calls => Source.Executions;
    public string Cpu => Display.Duration(Source.TotalCpuMilliseconds);
    public string Elapsed => Display.Duration(Source.TotalDurationMilliseconds);
    public string Reads => Source.TotalLogicalReads.ToString("N0");
    public string MemoryUsed => Display.Bytes(Source.TotalUsedMemoryBytes);
    public string Preview => Display.Preview(Source.SqlText);
    public Measurements Details => new($"Query Store ID {Id} · Query hash {Source.QueryHash}",
    [
        new("Totals", [new("Executions", Calls.ToString("N0")), new("Total CPU", Cpu), new("Total elapsed", Elapsed),
            new("Page reads", Reads), new("Rows returned", Source.TotalRows.ToString("N0")), new("Used (total)", MemoryUsed)]),
        new("Per execution", [new("Average CPU", Display.Duration(Calls > 0 ? (double)Source.TotalCpuMilliseconds / Calls : 0)),
            new("Average elapsed", Display.Duration(Calls > 0 ? (double)Source.TotalDurationMilliseconds / Calls : 0)),
            new("Rows per run", Calls > 0 ? Display.Count((double)Source.TotalRows / Calls) : "—"),
            new("Reads per row", Display.Ratio(Source.TotalLogicalReads, Source.TotalRows)),
            new("Worst elapsed", Display.Duration(Source.MaxDurationMilliseconds))]),
        new("Waits (summed task time)", Source.Waits.Count == 0 ? [new("Recorded", "None")]
            : Source.Waits.Select(w => new Metric(w.Category, Display.Duration(w.Milliseconds))).ToArray())
    ], "Covers the Query Store time slots overlapping your range. Wait categories can overlap.", Source.QueryHash);
    public string Sql => Source.SqlText;
}
public sealed record RequestRow(RecordedRequest Source, string Flag = "")
{
    public string Seen => $"{Source.FirstSeen.ToLocalTime():MM-dd HH:mm:ss} – {Source.LastSeen.ToLocalTime():HH:mm:ss}";
    public int Session => Source.SessionId;
    // Columns show formatted text, so they sort by these instead.
    public DateTimeOffset SeenValue => Source.FirstSeen;
    public long? ElapsedValue => Source.LongestElapsedMilliseconds;
    public int? BlockerValue => Source.BlockedBy;
    public string Database => Source.DatabaseName ?? "—";
    public string Application => Source.Application ?? "—";
    public string Elapsed => Source.LongestElapsedMilliseconds is { } ms ? Display.Duration(ms) : "—";
    public string Blocker => Source.BlockedBy?.ToString(CultureInfo.InvariantCulture) ?? "—";
    public string Waits => Source.Waits.Length == 0 ? "—" : Source.Waits;
    public string Preview => Display.Preview(Source.SqlText);
    public string Sql => Source.SqlText ?? "SQL text unavailable";
}
public sealed record RecordedQueryRow(RecordedQuery Source)
{
    public string Peak => Display.Count(Math.Round(Source.PeakPerMinute));
    public string Database => Source.DatabaseName ?? "Unknown database";
    public long Calls => Source.Executions;
    public string Cpu => Display.Duration(Source.CpuMicroseconds / 1000d);
    public string Elapsed => Display.Duration(Source.DurationMicroseconds / 1000d);
    public string Reads => Source.LogicalReads.ToString("N0");
    public string Preview => Display.Preview(Source.SqlText);
    public string Sql => Source.SqlText ?? "SQL text unavailable";
    private double PerRun(long total) => Calls > 0 ? (double)total / Calls : 0;
    public Measurements Details(string hash) => new(hash.Length > 0 ? $"{Database} · Query hash {hash}" : Database,
    [
        new("Per execution", [new("Average elapsed", Display.Duration(PerRun(Source.DurationMicroseconds) / 1000)),
            new("Average CPU", Display.Duration(PerRun(Source.CpuMicroseconds) / 1000)),
            new("Average page reads", Display.Count(PerRun(Source.LogicalReads)))]),
        new("Totals", [new("Executions", Calls.ToString("N0")), new("Total CPU", Cpu), new("Total elapsed", Elapsed), new("Page reads", Reads)]),
        new("Rate", [new("Peak runs per minute", Peak)])
    ], "Counted while QueryLens was profiling, from one reading to the next.", hash.Length > 0 ? hash : null);
}
public sealed record NPlusOneRow(NPlusOne Source)
{
    public string Database => Source.DatabaseName ?? "Unknown database";
    public string Child => Display.Preview(Source.ChildSql);
    public string Parent => Display.Preview(Source.ParentSql);
    public string Runs => Source.ChildRuns.ToString("N0");
    public string PerParent => Source.ParentRuns > 0 ? Display.Count((double)Source.ChildRuns / Source.ParentRuns) : "—";
    public string Time => Display.Duration(Source.ChildDurationMicroseconds / 1000d);
    public int Readings => Source.Readings;
    public string Sql => $"-- Potential parent query: this returned {Source.ParentRows:N0} rows in {Source.ParentRuns:N0} run(s)\n{Source.ParentSql ?? "-- SQL text unavailable"}\n\n"
        + $"-- Then this ran {Source.ChildRuns:N0} times\n{Source.ChildSql ?? "-- SQL text unavailable"}";
}
public sealed record WaitRow(string Name, long Milliseconds, long Tasks)
{
    public string Duration => Display.Duration(Milliseconds);
    public string Meaning => WaitHelp.Describe(Name);
}
