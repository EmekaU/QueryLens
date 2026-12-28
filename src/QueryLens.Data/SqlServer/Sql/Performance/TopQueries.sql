-- From the plan cache, so it covers only statements still cached. Times are stored in microseconds.
-- Returns the @Top of every ranking the UI offers (total and average CPU, total and average duration,
-- executions, page reads and used memory), combined.
-- The same statement in two databases has one query hash, so the database is part of every group.
WITH /*querylens*/ stats AS (
    SELECT q.*, a.database_id,
        -- Some statements have no query hash; keep each of those separate.
        CASE WHEN q.query_hash = 0x0000000000000000
            THEN q.sql_handle + CAST(q.statement_start_offset AS binary(4))
            ELSE q.query_hash
        END AS group_key
    FROM sys.dm_exec_query_stats AS q
    -- The plan records its database even for ad-hoc text, where dm_exec_sql_text returns null.
    OUTER APPLY (
        SELECT CAST(value AS int) AS database_id
        FROM sys.dm_exec_plan_attributes(q.plan_handle)
        WHERE attribute = N'dbid'
    ) AS a
),
grouped AS (
    SELECT
        database_id, query_hash, sql_handle, statement_start_offset, statement_end_offset,
        SUM(execution_count) OVER (PARTITION BY database_id, group_key) AS executions,
        SUM(total_worker_time) OVER (PARTITION BY database_id, group_key) AS cpu,
        SUM(total_elapsed_time) OVER (PARTITION BY database_id, group_key) AS duration,
        SUM(total_logical_reads) OVER (PARTITION BY database_id, group_key) AS reads,
        SUM(total_grant_kb) OVER (PARTITION BY database_id, group_key) AS grant_kb,
        SUM(total_used_grant_kb) OVER (PARTITION BY database_id, group_key) AS used_grant_kb,
        SUM(total_spills) OVER (PARTITION BY database_id, group_key) AS spills,
        SUM(total_rows) OVER (PARTITION BY database_id, group_key) AS returned,
        MAX(max_elapsed_time) OVER (PARTITION BY database_id, group_key) AS worst_duration,
        MAX(max_dop) OVER (PARTITION BY database_id, group_key) AS max_dop,
        MAX(last_execution_time) OVER (PARTITION BY database_id, group_key) AS last_run,
        ROW_NUMBER() OVER (PARTITION BY database_id, group_key ORDER BY last_execution_time DESC) AS recency
    FROM stats
),
ranked AS (
    -- One row per group, carrying the text location of its latest run.
    SELECT *,
        ROW_NUMBER() OVER (ORDER BY cpu DESC) AS cpu_rank,
        ROW_NUMBER() OVER (ORDER BY duration DESC) AS duration_rank,
        ROW_NUMBER() OVER (ORDER BY duration / NULLIF(executions, 0) DESC) AS average_rank,
        ROW_NUMBER() OVER (ORDER BY cpu / NULLIF(executions, 0) DESC) AS average_cpu_rank,
        ROW_NUMBER() OVER (ORDER BY executions DESC) AS executions_rank,
        ROW_NUMBER() OVER (ORDER BY reads DESC) AS reads_rank,
        ROW_NUMBER() OVER (ORDER BY used_grant_kb DESC) AS memory_rank
    FROM grouped
    WHERE recency = 1
)
SELECT
    DB_NAME(r.database_id) AS DatabaseName,
    CONVERT(varchar(18), r.query_hash, 1) AS QueryHash,
    r.executions AS Executions,
    CAST(r.cpu AS float) / 1000 AS TotalCpuMilliseconds,
    CAST(r.duration AS float) / 1000 AS TotalDurationMilliseconds,
    r.reads AS TotalLogicalReads,
    r.grant_kb * 1024 AS TotalGrantedMemoryBytes,
    r.used_grant_kb * 1024 AS TotalUsedMemoryBytes,
    r.spills AS TotalSpilledPages,
    CAST(r.max_dop AS int) AS MaxDop,
    -- The plan cache records server time; the app shows local time.
    DATEADD(MINUTE, DATEDIFF(MINUTE, SYSDATETIME(), SYSUTCDATETIME()), r.last_run) AS LastExecutionUtc,
    LEFT(SUBSTRING(t.text, r.statement_start_offset / 2 + 1,
        (CASE r.statement_end_offset WHEN -1 THEN DATALENGTH(t.text) ELSE r.statement_end_offset END
            - r.statement_start_offset) / 2 + 1), 4000) AS SqlText,
    r.returned AS TotalRows,
    CAST(r.worst_duration AS float) / 1000 AS MaxDurationMilliseconds
FROM ranked AS r
OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS t
WHERE ISNULL(t.text, N'') NOT LIKE N'%/*querylens*/%' AND (r.cpu_rank <= @Top OR r.duration_rank <= @Top OR r.average_rank <= @Top OR r.average_cpu_rank <= @Top
    OR r.executions_rank <= @Top OR r.reads_rank <= @Top OR r.memory_rank <= @Top)
ORDER BY r.cpu DESC;
