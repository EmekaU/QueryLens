-- Queries holding or waiting for memory right now. GrantedBytes is null while waiting.
SELECT
    CAST(g.session_id AS int) AS SessionId,
    CAST(g.dop AS int) AS Dop,
    g.requested_memory_kb * 1024 AS RequestedBytes,
    g.granted_memory_kb * 1024 AS GrantedBytes,
    g.used_memory_kb * 1024 AS UsedBytes,
    g.ideal_memory_kb * 1024 AS IdealBytes,
    g.wait_time_ms AS WaitMilliseconds,
    t.text AS SqlText
FROM sys.dm_exec_query_memory_grants AS g
OUTER APPLY sys.dm_exec_sql_text(g.sql_handle) AS t
WHERE g.session_id <> @@SPID
ORDER BY g.requested_memory_kb DESC;
