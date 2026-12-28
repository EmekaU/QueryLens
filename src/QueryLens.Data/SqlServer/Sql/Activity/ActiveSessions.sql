-- Idle sessions are listed only when they hold a transaction open, unless @IncludeIdle is 1.
-- SentText is the last batch or call the client sent; SqlText is what is running, such as a procedure body.
-- CPU, reads and writes are for the running request, or session totals when idle.
SELECT /*querylens*/ TOP (@Top)
    CAST(s.session_id AS int) AS SessionId,
    s.login_name AS LoginName,
    s.host_name AS HostName,
    s.program_name AS ProgramName,
    DB_NAME(ISNULL(r.database_id, s.database_id)) AS DatabaseName,
    ISNULL(r.status, s.status) AS Status,
    r.command AS Command,
    r.wait_type AS WaitType,
    CAST(r.wait_time AS bigint) AS WaitMilliseconds,
    r.wait_resource AS WaitResource,
    CAST(CASE WHEN r.blocking_session_id <> s.session_id THEN NULLIF(r.blocking_session_id, 0) END AS int)
        AS BlockingSessionId,
    CAST(r.dop AS int) AS Dop,
    m.requested_memory_kb * 1024 AS RequestedMemoryBytes,
    m.granted_memory_kb * 1024 AS GrantedMemoryBytes,
    r.start_time AS StartTime,
    CAST(s.open_transaction_count AS int) AS OpenTransactionCount,
    CAST(ISNULL(r.cpu_time, s.cpu_time) AS bigint) AS CpuMilliseconds,
    ISNULL(r.reads, s.reads) AS Reads,
    ISNULL(r.writes, s.writes) AS Writes,
    CAST(r.total_elapsed_time AS bigint) AS ElapsedMilliseconds,
    LEFT(t.text, 4000) AS SqlText,
    -- A procedure command arrives as name;1, so the suffix is trimmed.
    LEFT(CASE WHEN b.event_type = N'RPC Event' AND CHARINDEX(N';', b.event_info) > 0
        THEN LEFT(b.event_info, CHARINDEX(N';', b.event_info) - 1)
        ELSE b.event_info
    END, 4000) AS SentText,
    CONVERT(varchar(18), r.query_hash, 1) AS QueryHash
FROM sys.dm_exec_sessions AS s
LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = s.session_id
OUTER APPLY (
    SELECT TOP (1) most_recent_sql_handle
    FROM sys.dm_exec_connections
    WHERE session_id = s.session_id
    ORDER BY connect_time
) AS c
OUTER APPLY (
    SELECT TOP (1) requested_memory_kb, granted_memory_kb
    FROM sys.dm_exec_query_memory_grants
    WHERE session_id = r.session_id AND request_id = r.request_id
    ORDER BY requested_memory_kb DESC
) AS m
OUTER APPLY sys.dm_exec_sql_text(ISNULL(r.sql_handle, c.most_recent_sql_handle)) AS t
OUTER APPLY sys.dm_exec_input_buffer(s.session_id, r.request_id) AS b
WHERE s.is_user_process = 1
    AND s.session_id <> @@SPID
    AND (@IncludeIdle = 1 OR r.session_id IS NOT NULL OR s.open_transaction_count > 0)
ORDER BY ISNULL(r.total_elapsed_time, 0) DESC, s.session_id;
