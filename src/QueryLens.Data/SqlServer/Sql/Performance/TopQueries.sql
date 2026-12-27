-- From the plan cache, so it covers only statements still cached. Times are stored in microseconds.
-- Returns the @Top by total CPU, total duration and average duration, combined.
-- The same statement in two databases has one query hash, so the database is part of every group.
WITH stats AS (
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
        ROW_NUMBER() OVER (ORDER BY duration / executions DESC) AS average_rank
    FROM grouped
    WHERE recency = 1
)
SELECT
    DB_NAME(r.database_id) AS DatabaseName,
    CONVERT(varchar(18), r.query_hash, 1) AS QueryHash,
    r.executions AS Executions,
    r.cpu / 1000 AS TotalCpuMilliseconds,
    r.duration / 1000 AS TotalDurationMilliseconds,
    r.reads AS TotalLogicalReads,
    r.grant_kb * 1024 AS TotalGrantedMemoryBytes,
    r.used_grant_kb * 1024 AS TotalUsedMemoryBytes,
    r.spills AS TotalSpilledPages,
    CAST(r.max_dop AS int) AS MaxDop,
    r.last_run AS LastExecution,
    SUBSTRING(t.text, r.statement_start_offset / 2 + 1,
        (CASE r.statement_end_offset WHEN -1 THEN DATALENGTH(t.text) ELSE r.statement_end_offset END
            - r.statement_start_offset) / 2 + 1) AS SqlText
FROM ranked AS r
OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS t
WHERE r.cpu_rank <= @Top OR r.duration_rank <= @Top OR r.average_rank <= @Top
ORDER BY r.cpu DESC;
