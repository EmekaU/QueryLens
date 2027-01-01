-- Current database only; needs SQL Server 2017 or later with Query Store on.
-- Statements that ran between @From and @To: the @Top of every ranking the UI offers, one row per wait category.
-- Query Store keeps time in intervals, so every interval overlapping the range is counted whole.
WITH /*querylens*/ intervals AS (
    SELECT runtime_stats_interval_id, start_time, end_time
    FROM sys.query_store_runtime_stats_interval
    WHERE start_time < @To AND end_time > @From
),
totals AS (
    SELECT
        p.query_id,
        SUM(r.count_executions) AS executions,
        SUM(r.avg_duration * r.count_executions) AS duration,
        SUM(r.avg_cpu_time * r.count_executions) AS cpu,
        SUM(r.avg_logical_io_reads * r.count_executions) AS reads,
        SUM(r.avg_query_max_used_memory * r.count_executions) AS memory_pages,
        SUM(r.avg_rowcount * r.count_executions) AS returned,
        MAX(r.max_duration) AS worst_duration,
        MAX(r.max_dop) AS max_dop
    FROM sys.query_store_runtime_stats AS r
    JOIN intervals AS i ON i.runtime_stats_interval_id = r.runtime_stats_interval_id
    JOIN sys.query_store_plan AS p ON p.plan_id = r.plan_id
    -- Leaves out QueryLens's own monitoring statements.
    WHERE p.query_id NOT IN (
        SELECT own.query_id
        FROM sys.query_store_query AS own
        JOIN sys.query_store_query_text AS own_text ON own_text.query_text_id = own.query_text_id
        WHERE own_text.query_sql_text LIKE N'%/*querylens*/%'
    )
    GROUP BY p.query_id
),
ranked AS (
    SELECT *,
        ROW_NUMBER() OVER (ORDER BY duration DESC) AS duration_rank,
        ROW_NUMBER() OVER (ORDER BY cpu DESC) AS cpu_rank,
        ROW_NUMBER() OVER (ORDER BY duration / NULLIF(executions, 0) DESC) AS average_rank,
        ROW_NUMBER() OVER (ORDER BY cpu / NULLIF(executions, 0) DESC) AS average_cpu_rank,
        ROW_NUMBER() OVER (ORDER BY executions DESC) AS executions_rank,
        ROW_NUMBER() OVER (ORDER BY reads DESC) AS reads_rank,
        ROW_NUMBER() OVER (ORDER BY memory_pages DESC) AS memory_rank
    FROM totals
),
busiest AS (
    SELECT * FROM ranked
    WHERE duration_rank <= @Top OR cpu_rank <= @Top OR average_rank <= @Top OR average_cpu_rank <= @Top
        OR executions_rank <= @Top OR reads_rank <= @Top OR memory_rank <= @Top
),
waits AS (
    SELECT
        p.query_id,
        w.wait_category_desc AS category,
        SUM(w.total_query_wait_time_ms) AS wait_ms
    FROM sys.query_store_wait_stats AS w
    JOIN intervals AS i ON i.runtime_stats_interval_id = w.runtime_stats_interval_id
    JOIN sys.query_store_plan AS p ON p.plan_id = w.plan_id
    GROUP BY p.query_id, w.wait_category_desc
)
SELECT
    b.query_id AS QueryId,
    CONVERT(varchar(18), q.query_hash, 1) AS QueryHash,
    b.executions AS Executions,
    CAST(b.duration / 1000.0 AS float) AS TotalDurationMilliseconds,
    CAST(b.cpu / 1000.0 AS float) AS TotalCpuMilliseconds,
    CAST(b.reads AS bigint) AS TotalLogicalReads,
    CAST(b.memory_pages * 8192 AS bigint) AS TotalUsedMemoryBytes,
    (SELECT MIN(start_time) FROM intervals) AS CoveredFrom,
    (SELECT MAX(end_time) FROM intervals) AS CoveredTo,
    t.query_sql_text AS SqlText,
    CAST(ROUND(b.returned, 0) AS bigint) AS TotalRows,
    CAST(b.worst_duration / 1000.0 AS float) AS MaxDurationMilliseconds,
    CAST(b.max_dop AS int) AS MaxDop,
    w.category AS WaitCategory,
    w.wait_ms AS WaitMilliseconds
FROM busiest AS b
JOIN sys.query_store_query AS q ON q.query_id = b.query_id
JOIN sys.query_store_query_text AS t ON t.query_text_id = q.query_text_id
LEFT JOIN waits AS w ON w.query_id = b.query_id
ORDER BY b.duration DESC, b.query_id, w.wait_ms DESC;
