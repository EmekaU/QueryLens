-- One row for each session that is blocked or is blocking another.
-- A blocker can be idle (no request). -2 and -3 are lock holders that have no session.
-- -4 and -5 only mean a latch owner is unknown, so they are not part of any chain.
-- A request waiting on itself is parallelism, not blocking.
WITH /*querylens*/ blocked AS (
    SELECT session_id, blocking_session_id
    FROM sys.dm_exec_requests
    WHERE (blocking_session_id > 0 OR blocking_session_id IN (-2, -3))
        AND blocking_session_id <> session_id
),
involved AS (
    SELECT session_id FROM blocked
    UNION
    SELECT blocking_session_id FROM blocked
)
SELECT
    CAST(i.session_id AS int) AS SessionId,
    CAST(CASE WHEN r.blocking_session_id <> i.session_id
            AND (r.blocking_session_id > 0 OR r.blocking_session_id IN (-2, -3))
        THEN r.blocking_session_id END AS int)
        AS BlockingSessionId,
    s.login_name AS LoginName,
    DB_NAME(ISNULL(r.database_id, s.database_id)) AS DatabaseName,
    ISNULL(r.status, s.status) AS Status,
    r.wait_type AS WaitType,
    CAST(r.wait_time AS bigint) AS WaitMilliseconds,
    r.wait_resource AS WaitResource,
    t.text AS SqlText
FROM involved AS i
LEFT JOIN sys.dm_exec_sessions AS s ON s.session_id = i.session_id
LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = i.session_id
OUTER APPLY (
    SELECT TOP (1) most_recent_sql_handle
    FROM sys.dm_exec_connections
    WHERE session_id = i.session_id
    ORDER BY connect_time
) AS c
OUTER APPLY sys.dm_exec_sql_text(ISNULL(r.sql_handle, c.most_recent_sql_handle)) AS t;
