-- Current database only; needs SQL Server 2017 or later with Query Store on.
-- The @Top statements by total duration in the last @Hours, one row per wait category.
-- Query Store keeps time in intervals, so the window is approximate.
WITH intervals AS (
    SELECT runtime_stats_interval_id
    FROM sys.query_store_runtime_stats_interval
    WHERE end_time >= DATEADD(HOUR, -@Hours, SYSUTCDATETIME())
),
busiest AS (
    SELECT TOP (@Top)
        p.query_id,
        SUM(r.count_executions) AS executions,
        SUM(r.avg_duration * r.count_executions) AS duration,
        SUM(r.avg_cpu_time * r.count_executions) AS cpu
    FROM sys.query_store_runtime_stats AS r
    JOIN intervals AS i ON i.runtime_stats_interval_id = r.runtime_stats_interval_id
    JOIN sys.query_store_plan AS p ON p.plan_id = r.plan_id
    GROUP BY p.query_id
    ORDER BY duration DESC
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
    CAST(b.duration / 1000 AS bigint) AS TotalDurationMilliseconds,
    CAST(b.cpu / 1000 AS bigint) AS TotalCpuMilliseconds,
    t.query_sql_text AS SqlText,
    w.category AS WaitCategory,
    w.wait_ms AS WaitMilliseconds
FROM busiest AS b
JOIN sys.query_store_query AS q ON q.query_id = b.query_id
JOIN sys.query_store_query_text AS t ON t.query_text_id = q.query_text_id
LEFT JOIN waits AS w ON w.query_id = b.query_id
ORDER BY b.duration DESC, b.query_id, w.wait_ms DESC;
