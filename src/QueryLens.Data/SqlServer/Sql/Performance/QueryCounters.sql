-- Running totals per statement and database, for working out what changed between two readings.
-- With @Since, only statements that finished a run after it (server time). Created is when the oldest surviving plan was cached.
WITH /*querylens*/ stats AS (
    SELECT q.*, a.database_id,
        -- Statistics are added when a run ends, so a long run is newer than its start time.
        DATEADD(MILLISECOND, CAST(q.last_elapsed_time / 1000 AS int), q.last_execution_time) AS finished,
        CASE WHEN q.query_hash = 0x0000000000000000
            THEN q.sql_handle + CAST(q.statement_start_offset AS binary(4))
            ELSE q.query_hash
        END AS group_key
    FROM sys.dm_exec_query_stats AS q
    OUTER APPLY (
        SELECT CAST(value AS int) AS database_id
        FROM sys.dm_exec_plan_attributes(q.plan_handle)
        WHERE attribute = N'dbid'
    ) AS a
),
grouped AS (
    SELECT
        database_id, group_key, sql_handle, statement_start_offset, statement_end_offset,
        SUM(execution_count) OVER (PARTITION BY database_id, group_key) AS executions,
        SUM(total_worker_time) OVER (PARTITION BY database_id, group_key) AS cpu,
        SUM(total_elapsed_time) OVER (PARTITION BY database_id, group_key) AS duration,
        SUM(total_logical_reads) OVER (PARTITION BY database_id, group_key) AS reads,
        MAX(max_dop) OVER (PARTITION BY database_id, group_key) AS max_dop,
        MIN(creation_time) OVER (PARTITION BY database_id, group_key) AS created,
        MAX(finished) OVER (PARTITION BY database_id, group_key) AS last_finished,
        ROW_NUMBER() OVER (PARTITION BY database_id, group_key ORDER BY last_execution_time DESC) AS recency
    FROM stats
)
SELECT TOP (5000)
    CONCAT(g.database_id, ':', CONVERT(varchar(130), g.group_key, 1)) AS StatementKey,
    DB_NAME(g.database_id) AS DatabaseName,
    g.executions AS Executions,
    g.cpu AS CpuMicroseconds,
    g.duration AS DurationMicroseconds,
    g.reads AS LogicalReads,
    g.created AS Created,
    LEFT(SUBSTRING(t.text, g.statement_start_offset / 2 + 1,
        (CASE g.statement_end_offset WHEN -1 THEN DATALENGTH(t.text) ELSE g.statement_end_offset END
            - g.statement_start_offset) / 2 + 1), 4000) AS SqlText,
    CAST(g.max_dop AS int) AS MaxDop
FROM grouped AS g
OUTER APPLY sys.dm_exec_sql_text(g.sql_handle) AS t
WHERE g.recency = 1 AND ISNULL(t.text, N'') NOT LIKE N'%/*querylens*/%' AND (@Since IS NULL OR g.last_finished >= DATEADD(SECOND, -1, @Since))
ORDER BY g.last_finished DESC;
