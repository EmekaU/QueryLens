using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;
using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;

namespace QueryLens.History;

/// <summary>
/// The last 3 days of what was seen on each server, in a SQLite file only this user can read.
/// SQL text is stored as it was collected, masked or not, and masked again on reading when asked.
/// Each SQL text is kept once, in its own table. The file is created by the first write.
/// </summary>
public sealed class HistoryStore(string path, TimeProvider? clock = null)
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(3);
    // Samples further apart than this mean recording stopped in between.
    private const long SampleGap = 30_000;
    private const long ReadingGap = 180_000;
    private const int RowLimit = 500;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _sync = new();

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QueryLens", "history.db");

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();
    private static DateTimeOffset Time(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);

    private SqliteConnection Open()
    {
        var isNew = !File.Exists(path);
        if (isNew)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.Create(path).Dispose();
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        // secure_delete overwrites pruned rows instead of leaving them in the file.
        db.Execute("""
            PRAGMA secure_delete = ON;
            CREATE TABLE IF NOT EXISTS spans (server TEXT, start INTEGER, last INTEGER);
            CREATE TABLE IF NOT EXISTS requests (server TEXT, request TEXT, first INTEGER, last INTEGER, session INTEGER,
                db TEXT, app TEXT, login TEXT, elapsed INTEGER, blocker INTEGER, waits TEXT, sql TEXT, masked INTEGER,
                PRIMARY KEY (server, request));
            CREATE TABLE IF NOT EXISTS counters (server TEXT, statement TEXT, seen INTEGER, executions INTEGER,
                cpu INTEGER, duration INTEGER, reads INTEGER, PRIMARY KEY (server, statement));
            CREATE TABLE IF NOT EXISTS queries (server TEXT, start INTEGER, last INTEGER, gap INTEGER, statement TEXT,
                db TEXT, executions INTEGER, cpu INTEGER, duration INTEGER, reads INTEGER, sql TEXT, masked INTEGER);
            CREATE TABLE IF NOT EXISTS wait_counters (server TEXT, wait TEXT, tasks INTEGER, ms INTEGER, PRIMARY KEY (server, wait));
            CREATE TABLE IF NOT EXISTS waits (server TEXT, last INTEGER, wait TEXT, tasks INTEGER, ms INTEGER);
            CREATE TABLE IF NOT EXISTS readings (server TEXT PRIMARY KEY, last INTEGER, server_time TEXT);
            CREATE TABLE IF NOT EXISTS counter_coverage (server TEXT, start INTEGER, last INTEGER);
            CREATE INDEX IF NOT EXISTS counter_coverage_time ON counter_coverage (server, last);
            CREATE TABLE IF NOT EXISTS baselines (server TEXT PRIMARY KEY, server_time TEXT);
            CREATE TABLE IF NOT EXISTS deadlock_links (server TEXT, at INTEGER, db TEXT, hash TEXT, PRIMARY KEY (server, at, db, hash));
            CREATE INDEX IF NOT EXISTS queries_time ON queries (server, last);
            CREATE INDEX IF NOT EXISTS queries_statement ON queries (server, statement, last);
            CREATE INDEX IF NOT EXISTS requests_time ON requests (server, last, first);
            CREATE TABLE IF NOT EXISTS patterns (server TEXT, db TEXT, parent TEXT, child TEXT, hour INTEGER, times INTEGER,
                rows INTEGER, runs INTEGER, last INTEGER, parent_text TEXT, child_text TEXT, masked INTEGER,
                PRIMARY KEY (server, db, parent, child, hour));
            """);
        // Added after the first release. Rows saved before then stay NULL, and keep their text in the sql column.
        db.Execute("CREATE TABLE IF NOT EXISTS texts (hash TEXT PRIMARY KEY, sql TEXT NOT NULL)");
        AddColumn(db, "requests", "hashes", "TEXT");
        AddColumn(db, "requests", "text", "TEXT");
        AddColumn(db, "queries", "text", "TEXT");
        AddColumn(db, "queries", "dop", "INTEGER");
        return db;
    }

    private static void AddColumn(SqliteConnection db, string table, string column, string type = "INTEGER")
    {
        if (db.ExecuteScalar<long>($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'") == 0)
            db.Execute($"ALTER TABLE {table} ADD COLUMN {column} {type}");
    }

    /// <summary>Saves a SQL text if it is new and returns the key rows refer to it by.</summary>
    private static string? Keep(SqliteConnection db, SqliteTransaction tx, string? sql)
    {
        if (sql is null) return null;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql)));
        db.Execute("INSERT OR IGNORE INTO texts VALUES (@hash, @sql)", new { hash, sql }, tx);
        return hash;
    }

    /// <summary>Notes that the server was being watched now, and what was running.</summary>
    public void AddSample(string server, IReadOnlyList<ActiveSession> sessions, bool masked)
    {
        lock (_sync)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            var now = Now;
            var extended = db.Execute(
                "UPDATE spans SET last = @now WHERE rowid = (SELECT rowid FROM spans WHERE server = @server ORDER BY last DESC LIMIT 1) AND @now - last <= @SampleGap",
                new { server, now, SampleGap }, tx);
            if (extended == 0) db.Execute("INSERT INTO spans VALUES (@server, @now, @now)", new { server, now }, tx);

            // Idle sessions have no request to record.
            foreach (var s in sessions.Where(s => s.StartTime.HasValue))
            {
                var sql = s.SentText ?? s.SqlText;
                db.Execute("""
                    INSERT INTO requests (server, request, first, last, session, db, app, login, elapsed, blocker, waits, masked, hashes, text)
                    VALUES (@server, @request, @now, @now, @session, @dbName, @app, @login, @elapsed, @blocker, @wait, @masked, @hash, @text)
                    ON CONFLICT (server, request) DO UPDATE SET
                        last = @now,
                        elapsed = MAX(IFNULL(elapsed, 0), IFNULL(@elapsed, 0)),
                        blocker = IFNULL(@blocker, blocker),
                        hashes = CASE WHEN @hash = '' OR instr(', ' || IFNULL(hashes, '') || ', ', ', ' || @hash || ', ') > 0 THEN hashes
                                      WHEN IFNULL(hashes, '') = '' THEN @hash ELSE hashes || ', ' || @hash END,
                        waits = CASE WHEN @wait = '' OR instr(', ' || waits || ', ', ', ' || @wait || ', ') > 0 THEN waits
                                     WHEN waits = '' THEN @wait ELSE waits || ', ' || @wait END
                    """, new
                {
                    server, now, request = $"{s.SessionId}/{s.StartTime:O}", session = s.SessionId, dbName = s.DatabaseName,
                    app = s.ProgramName, login = s.LoginName, elapsed = s.ElapsedMilliseconds, blocker = s.BlockingSessionId,
                    wait = s.WaitType ?? "", text = Keep(db, tx, sql), masked, hash = s.QueryHash ?? ""
                }, tx);
            }
            tx.Commit();
        }
    }

    /// <summary>
    /// Counts N+1 cases. A pattern has one row for each hour it was seen, however often that was,
    /// and its two SQL texts are kept once.
    /// </summary>
    public void AddPatterns(string server, string database, IReadOnlyList<NPlusOneMatch> matches, bool masked)
    {
        if (matches.Count == 0) return;
        lock (_sync)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            var oldest = Now - (long)Retention.TotalMilliseconds;
            foreach (var m in matches)
            {
                var at = new DateTimeOffset(DateTime.SpecifyKind(m.At, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
                if (at < oldest) continue;
                db.Execute("""
                    INSERT INTO patterns VALUES (@server, @database, @parent, @child, @hour, 1, @Rows, @Runs, @at, @parentText, @childText, @masked)
                    ON CONFLICT (server, db, parent, child, hour) DO UPDATE SET times = times + 1,
                        rows = CASE WHEN @Runs > runs THEN @Rows ELSE rows END, runs = MAX(runs, @Runs), last = MAX(last, @at)
                    """, new
                {
                    server, database, parent = NPlusOneDetector.Key(m.ParentShape), child = NPlusOneDetector.Key(m.ChildShape),
                    hour = at - at % 3_600_000, m.Rows, m.Runs, at, masked,
                    parentText = Keep(db, tx, m.ParentSql), childText = Keep(db, tx, m.ChildSql)
                }, tx);
            }
            tx.Commit();
        }
    }

    /// <summary>The patterns seen between two times, to the nearest hour. Most lookups first.</summary>
    public IReadOnlyList<RecordedPattern> ReadPatterns(string server, DateTimeOffset from, DateTimeOffset to, bool mask)
    {
        lock (_sync)
        {
            if (!File.Exists(path)) return [];
            using var db = Open();
            var start = Math.Max(from.ToUnixTimeMilliseconds(), Now - (long)Retention.TotalMilliseconds);
            // SQLite takes the bare columns from the row holding MAX(p.runs).
            return db.Query<(string Db, string Parent, string Child, long Times, long Rows, long Runs, long Last, string ParentSql, string ChildSql, long Masked)>("""
                    SELECT p.db, p.parent, p.child, SUM(p.times), p.rows, MAX(p.runs), MAX(p.last), a.sql, b.sql, p.masked
                    FROM patterns p JOIN texts a ON a.hash = p.parent_text JOIN texts b ON b.hash = p.child_text
                    WHERE p.server = @server AND p.last >= @start AND p.hour <= @end
                    GROUP BY p.db, p.parent, p.child ORDER BY SUM(p.times) * MAX(p.runs) DESC LIMIT @limit
                    """, new { server, start, end = to.ToUnixTimeMilliseconds(), limit = RowLimit })
                .Select(r => new RecordedPattern(r.Db, r.Parent, r.Child,
                    mask && r.Masked == 0 ? SqlTextMasker.Mask(r.ParentSql)! : r.ParentSql,
                    mask && r.Masked == 0 ? SqlTextMasker.Mask(r.ChildSql)! : r.ChildSql,
                    r.Times, r.Rows, (int)r.Runs, Time(r.Last))).ToList();
        }
    }

    /// <summary>The server time of the last reading, or null when there is none recent enough to compare with.</summary>
    public DateTime? LastReadingServerTime(string server)
    {
        lock (_sync)
        {
            if (!File.Exists(path)) return null;
            using var db = Open();
            var text = db.QuerySingleOrDefault<string>("SELECT server_time FROM readings WHERE server = @server AND last >= @oldest",
                new { server, oldest = Now - (long)Retention.TotalMilliseconds });
            return text is null ? null : DateTime.Parse(text, null, System.Globalization.DateTimeStyles.RoundtripKind);
        }
    }

    /// <summary>Stores what changed since the previous reading. The first reading is only a starting point.</summary>
    public void AddReading(string server, CounterReading reading)
    {
        lock (_sync)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            var now = Now;
            var previous = db.QuerySingleOrDefault<(long Last, string ServerTime)?>(
                "SELECT last, server_time FROM readings WHERE server = @server AND last >= @oldest",
                new { server, oldest = now - (long)Retention.TotalMilliseconds }, tx);
            var since = previous is { } p ? DateTime.Parse(p.ServerTime, null, System.Globalization.DateTimeStyles.RoundtripKind) : (DateTime?)null;
            var gap = previous is { } q && now - q.Last > ReadingGap;
            if (since is null)
            {
                db.Execute("DELETE FROM counters WHERE server = @server", new { server }, tx);
                db.Execute("INSERT OR REPLACE INTO baselines VALUES (@server, @time)", new { server, time = reading.ServerTime.ToString("O") }, tx);
            }
            // The first reading lists everything cached, so a statement first seen later, from a plan
            // cached after it, is new work. Its first run may still have been going at the last reading.
            var baselineText = db.QuerySingleOrDefault<string>("SELECT server_time FROM baselines WHERE server = @server", new { server }, tx);
            var baseline = baselineText is null ? since : DateTime.Parse(baselineText, null, System.Globalization.DateTimeStyles.RoundtripKind);

            foreach (var c in reading.Queries)
            {
                var old = db.QuerySingleOrDefault<Totals>(
                    "SELECT executions AS Executions, cpu AS Cpu, duration AS Duration, reads AS Reads FROM counters WHERE server = @server AND statement = @StatementKey",
                    new { server, c.StatementKey }, tx);
                Totals? delta = null;
                if (since is not null)
                {
                    // Plans cached after the last reading are entirely new work, including after a restart.
                    if (c.Created > since || (old is null && c.Created >= baseline)) delta = new(c.Executions, c.CpuMicroseconds, c.DurationMicroseconds, c.LogicalReads);
                    else if (old is not null && c.Executions >= old.Executions)
                        delta = new(c.Executions - old.Executions, Math.Max(0, c.CpuMicroseconds - old.Cpu),
                            Math.Max(0, c.DurationMicroseconds - old.Duration), Math.Max(0, c.LogicalReads - old.Reads));
                }
                if (delta is { Executions: > 0 })
                    db.Execute("INSERT INTO queries (server, start, last, gap, statement, db, executions, cpu, duration, reads, masked, text, dop) VALUES (@server, @start, @now, @gap, @StatementKey, @DatabaseName, @Executions, @Cpu, @Duration, @Reads, @Masked, @Text, @MaxDop)",
                        new { server, start = previous!.Value.Last, now, gap, c.StatementKey, c.DatabaseName, delta.Executions, delta.Cpu, delta.Duration, delta.Reads, reading.Masked, Text = Keep(db, tx, c.SqlText), c.MaxDop }, tx);
                db.Execute("INSERT OR REPLACE INTO counters (server, statement, seen, executions, cpu, duration, reads) VALUES (@server, @StatementKey, @now, @Executions, @CpuMicroseconds, @DurationMicroseconds, @LogicalReads)",
                    new { server, c.StatementKey, now, c.Executions, c.CpuMicroseconds, c.DurationMicroseconds, c.LogicalReads }, tx);
            }

            foreach (var w in reading.Waits.Where(w => !w.IsBackground))
            {
                var old = db.QuerySingleOrDefault<(long Tasks, long Ms)?>(
                    "SELECT tasks, ms FROM wait_counters WHERE server = @server AND wait = @WaitType", new { server, w.WaitType }, tx);
                // Waits across a gap can't be placed in time, so they are left out.
                if (previous is not null && !gap)
                {
                    var reset = old is { } o && w.WaitMilliseconds < o.Ms;
                    var ms = reset || old is null ? w.WaitMilliseconds : w.WaitMilliseconds - old.Value.Ms;
                    var tasks = reset || old is null ? w.WaitCount : Math.Max(0, w.WaitCount - old.Value.Tasks);
                    if (ms > 0) db.Execute("INSERT INTO waits VALUES (@server, @now, @WaitType, @tasks, @ms)", new { server, now, w.WaitType, tasks, ms }, tx);
                }
                db.Execute("INSERT OR REPLACE INTO wait_counters VALUES (@server, @WaitType, @WaitCount, @WaitMilliseconds)",
                    new { server, w.WaitType, w.WaitCount, w.WaitMilliseconds }, tx);
            }

            if (previous is { } covered && !gap)
                db.Execute("INSERT INTO counter_coverage VALUES (@server, @start, @now)",
                    new { server, start = covered.Last, now }, tx);

            db.Execute("INSERT OR REPLACE INTO readings VALUES (@server, @now, @time)",
                new { server, now, time = reading.ServerTime.ToString("O") }, tx);
            tx.Commit();
        }
    }

    private sealed record Totals(long Executions, long Cpu, long Duration, long Reads);

    public DateTimeOffset? LastRecorded(string server)
    {
        lock (_sync)
        {
            if (!File.Exists(path)) return null;
            using var db = Open();
            var last = db.ExecuteScalar<long?>("SELECT MAX(last) FROM spans WHERE server = @server AND last >= @oldest",
                new { server, oldest = Now - (long)Retention.TotalMilliseconds });
            return last is { } ms ? Time(ms) : null;
        }
    }

    public HistoryReport Read(string server, DateTimeOffset from, DateTimeOffset to, bool mask)
    {
        lock (_sync)
        {
            var now = Now;
            var start = Math.Max(from.ToUnixTimeMilliseconds(), now - (long)Retention.TotalMilliseconds);
            var end = Math.Min(to.ToUnixTimeMilliseconds(), now);
            if (!File.Exists(path) || start >= end)
                return new([], start < end ? [new(Time(start), Time(end))] : [], [], [], [], [], false);

            using var db = Open();
            var args = new { server, start, end, limit = RowLimit + 1 };
            string? Show(string? sql, long masked) => mask && masked == 0 ? SqlTextMasker.Mask(sql) : sql;

            var recorded = db.Query<(long Start, long Last)>(
                    "SELECT start, last FROM spans WHERE server = @server AND last >= @start AND start <= @end ORDER BY start", args)
                .Select(s => (From: Math.Max(s.Start, start), To: Math.Min(s.Last, end))).ToList();
            var gaps = new List<Period>();
            var cursor = start;
            foreach (var span in recorded)
            {
                if (span.From - cursor > SampleGap) gaps.Add(new(Time(cursor), Time(span.From)));
                cursor = Math.Max(cursor, span.To);
            }
            if (end - cursor > SampleGap) gaps.Add(new(Time(cursor), Time(end)));

            var requests = db.Query<RequestRow>("""
                    SELECT first AS First, last AS Last, session AS Session, db AS Db, app AS App, login AS Login,
                        elapsed AS Elapsed, blocker AS Blocker, waits AS Waits, IFNULL(t.sql, r.sql) AS Sql, masked AS Masked, IFNULL(hashes, '') AS Hashes
                    FROM requests r LEFT JOIN texts t ON t.hash = r.text
                    WHERE server = @server AND last >= @start AND first <= @end ORDER BY last DESC, elapsed DESC LIMIT @limit
                    """, args)
                .Select(r => new RecordedRequest(Time(r.First), Time(r.Last), (int)r.Session, r.Db, r.App, r.Login,
                    r.Elapsed, (int?)r.Blocker, r.Waits, Show(r.Sql, r.Masked), r.Hashes)).ToList();

            // SQLite takes the bare columns from the row holding MAX(last).
            // The busiest reading of each statement. Readings shorter than a minute count as a whole one,
            // so a few runs just after connecting don't look like a high rate.
            var peaks = db.Query<(string Statement, double PerMinute)>(
                    "SELECT statement, MAX(executions * 60000.0 / MAX(last - start, 60000)) FROM queries WHERE server = @server AND gap = 0 AND last > @start AND last <= @end GROUP BY statement", args)
                .ToDictionary(p => p.Statement, p => p.PerMinute);

            var queries = db.Query<QueryRow>("""
                    SELECT statement AS Statement, db AS Db, SUM(executions) AS Executions, SUM(cpu) AS Cpu, SUM(duration) AS Duration,
                        SUM(reads) AS Reads, IFNULL(t.sql, q.sql) AS Sql, masked AS Masked, MAX(last) AS Last, MAX(dop) AS Dop
                    FROM queries q LEFT JOIN texts t ON t.hash = q.text WHERE server = @server AND gap = 0 AND last > @start AND last <= @end
                    GROUP BY statement ORDER BY Cpu DESC LIMIT @limit
                    """, args)
                .Select(q => new RecordedQuery(q.Db, q.Executions, q.Cpu, q.Duration, q.Reads, Show(q.Sql, q.Masked),
                    peaks.GetValueOrDefault(q.Statement), q.Statement, (int?)q.Dop)).ToList();

            var waits = db.Query<(string Wait, long Ms, long Tasks)>(
                    "SELECT wait, SUM(ms), SUM(tasks) FROM waits WHERE server = @server AND last > @start AND last <= @end GROUP BY wait ORDER BY SUM(ms) DESC LIMIT 20", args)
                .Select(w => new RecordedWait(w.Wait, w.Ms, w.Tasks)).ToList();

            var unrecorded = db.Query<(long Start, long Last, long Executions, long Cpu)>(
                    "SELECT start, last, SUM(executions), SUM(cpu) FROM queries WHERE server = @server AND gap = 1 AND last > @start AND start < @end GROUP BY start, last ORDER BY start", args)
                .Select(u => new UnrecordedWork(Time(u.Start), Time(u.Last), u.Executions, u.Cpu)).ToList();

            var coverage = db.Query<(long Start, long Last)>(
                "SELECT start, last FROM counter_coverage WHERE server = @server AND last > @start AND start < @end ORDER BY start", args)
                .Select(p => new Period(Time(p.Start), Time(p.Last))).ToArray();
            return new(recorded.Select(r => new Period(Time(r.From), Time(r.To))).ToList(), gaps,
                requests.Take(RowLimit).ToList(), queries.Take(RowLimit).ToList(), waits, unrecorded,
                requests.Count > RowLimit || queries.Count > RowLimit) { CounterCoverage = coverage };
        }
    }

    /// <summary>
    /// Thirty two-minute buckets starting at from. Counts are aggregated in SQLite across all
    /// retained requests, not the capped detail list. A request spanning buckets counts in each.
    /// Blocked means the request has an observed blocker, not that it was blocked throughout the bucket.
    /// </summary>
    public IReadOnlyList<TimelineBucket> ReadTimeline(string server, DateTimeOffset from)
    {
        const long bucketMs = 120_000;
        var start = from.ToUnixTimeMilliseconds();
        lock (_sync)
        {
            var buckets = Enumerable.Range(0, 30)
                .Select(i => new TimelineBucket(Time(start + i * bucketMs), Time(start + (i + 1) * bucketMs), 0, 0, false))
                .ToArray();
            if (!File.Exists(path)) return buckets;

            using var db = Open();
            var now = Now;
            var rows = db.Query<(long Index, long Requests, long Blocked, long Recorded)>("""
                WITH RECURSIVE buckets(i, start, finish) AS (
                    SELECT 0, @start, @start + @bucketMs
                    UNION ALL
                    SELECT i + 1, finish, finish + @bucketMs FROM buckets WHERE i < 29
                )
                SELECT b.i, COUNT(r.rowid),
                    SUM(CASE WHEN r.blocker IS NOT NULL THEN 1 ELSE 0 END),
                    EXISTS (SELECT 1 FROM spans s WHERE s.server = @server
                        AND s.start < b.finish AND s.last >= b.start
                        AND s.last >= @oldest AND s.start <= @now)
                FROM buckets b
                LEFT JOIN requests r ON r.server = @server
                    AND r.first < b.finish AND r.last >= b.start
                    AND r.last >= @oldest AND r.first <= @now
                GROUP BY b.i
                ORDER BY b.i
                """, new { server, start, bucketMs, now, oldest = now - (long)Retention.TotalMilliseconds });
            foreach (var row in rows)
            {
                var i = (int)row.Index;
                buckets[i] = buckets[i] with { Requests = row.Requests, Blocked = row.Blocked, IsRecorded = row.Recorded != 0 };
            }
            return buckets;
        }
    }

    public void AddDeadlockLinks(string server, IReadOnlyList<DeadlockLink> links)
    {
        if (links.Count == 0) return;
        lock (_sync)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            var oldest = Now - (long)Retention.TotalMilliseconds;
            foreach (var l in links)
            {
                var at = new DateTimeOffset(DateTime.SpecifyKind(l.OccurredUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
                if (at >= oldest) db.Execute("INSERT OR IGNORE INTO deadlock_links VALUES (@server, @at, @database, @QueryHash)",
                    new { server, at, database = l.DatabaseName ?? "", l.QueryHash }, tx);
            }
            tx.Commit();
        }
    }

    public IReadOnlyList<DeadlockLink> ReadDeadlockLinks(string server)
    {
        lock (_sync)
        {
            if (!File.Exists(path)) return [];
            using var db = Open();
            return db.Query<(long At, string Database, string Hash)>(
                    "SELECT at, db, hash FROM deadlock_links WHERE server = @server AND at >= @oldest",
                    new { server, oldest = Now - (long)Retention.TotalMilliseconds })
                .Select(r => new DeadlockLink(Time(r.At).UtcDateTime, r.Database, r.Hash)).ToList();
        }
    }

    /// <summary>Filter by query before applying the detail limit, independently of the global request list.</summary>
    public RequestEvidence ReadSightings(string server, string database, string hash, DateTimeOffset from, DateTimeOffset to, bool mask)
    {
        lock (_sync)
        {
            var start = Math.Max(from.ToUnixTimeMilliseconds(), Now - (long)Retention.TotalMilliseconds);
            var end = Math.Min(to.ToUnixTimeMilliseconds(), Now);
            if (!File.Exists(path) || start >= end || string.IsNullOrEmpty(hash)) return new([], false);
            using var db = Open();
            var rows = db.Query<RequestRow>("""
                SELECT first AS First, last AS Last, session AS Session, db AS Db, app AS App, login AS Login,
                    elapsed AS Elapsed, blocker AS Blocker, waits AS Waits, IFNULL(t.sql, r.sql) AS Sql, masked AS Masked, IFNULL(hashes, '') AS Hashes
                FROM requests r LEFT JOIN texts t ON t.hash = r.text
                WHERE server = @server AND (db IS NULL OR db = @database COLLATE NOCASE)
                    AND last >= @start AND first <= @end
                    AND instr(', ' || lower(IFNULL(hashes, '')) || ', ', ', ' || lower(@hash) || ', ') > 0
                ORDER BY last DESC, elapsed DESC LIMIT @limit
                """, new { server, database, hash, start, end, limit = RowLimit + 1 }).ToList();
            return new(rows.Take(RowLimit).Select(r => new RecordedRequest(Time(r.First), Time(r.Last), (int)r.Session,
                r.Db, r.App, r.Login, r.Elapsed, (int?)r.Blocker, r.Waits,
                mask && r.Masked == 0 ? SqlTextMasker.Mask(r.Sql) : r.Sql, r.Hashes)).ToArray(), rows.Count > RowLimit);
        }
    }

    private sealed class RequestRow
    {
        public long First { get; set; }
        public long Last { get; set; }
        public long Session { get; set; }
        public string? Db { get; set; }
        public string? App { get; set; }
        public string? Login { get; set; }
        public long? Elapsed { get; set; }
        public long? Blocker { get; set; }
        public string Waits { get; set; } = "";
        public string? Sql { get; set; }
        public long Masked { get; set; }
        public string Hashes { get; set; } = "";
    }

    private sealed class QueryRow
    {
        public string Statement { get; set; } = "";
        public string? Db { get; set; }
        public long Executions { get; set; }
        public long Cpu { get; set; }
        public long Duration { get; set; }
        public long Reads { get; set; }
        public string? Sql { get; set; }
        public long Masked { get; set; }
        public long? Dop { get; set; }
    }

    /// <summary>Removes everything older than the retention time.</summary>
    public void Prune()
    {
        lock (_sync)
        {
            if (!File.Exists(path)) return;
            using var db = Open();
            db.Execute("""
                DELETE FROM spans WHERE last < @oldest;
                UPDATE spans SET start = @oldest WHERE start < @oldest;
                DELETE FROM requests WHERE last < @oldest;
                DELETE FROM queries WHERE last < @oldest;
                DELETE FROM waits WHERE last < @oldest;
                DELETE FROM deadlock_links WHERE at < @oldest;
                DELETE FROM patterns WHERE last < @oldest;
                DELETE FROM counter_coverage WHERE last < @oldest;
                DELETE FROM readings WHERE last < @oldest;
                DELETE FROM counters WHERE server NOT IN (SELECT server FROM readings);
                DELETE FROM baselines WHERE server NOT IN (SELECT server FROM readings);
                DELETE FROM wait_counters WHERE server NOT IN (SELECT server FROM readings);
                DELETE FROM texts WHERE hash NOT IN (
                    SELECT text FROM queries WHERE text IS NOT NULL UNION SELECT text FROM requests WHERE text IS NOT NULL
                    UNION SELECT parent_text FROM patterns UNION SELECT child_text FROM patterns);
                """, new { oldest = Now - (long)Retention.TotalMilliseconds });
        }
    }

    public void Clear()
    {
        lock (_sync) File.Delete(path);
    }
}
