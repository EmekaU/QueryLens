-- Oldest first, so TOP never drops the longest-running ones.
-- A transaction can touch several databases, so log bytes are summed.
SELECT /*querylens*/ TOP (@Top)
    a.transaction_id AS TransactionId,
    CAST(s.session_id AS int) AS SessionId,
    s.login_name AS LoginName,
    DB_NAME(s.database_id) AS DatabaseName,
    s.status AS SessionStatus,
    DATEDIFF_BIG(SECOND, a.transaction_begin_time, SYSDATETIME()) AS AgeSeconds,
    l.LogBytes,
    t.text AS SqlText
FROM sys.dm_tran_session_transactions AS st
JOIN sys.dm_tran_active_transactions AS a ON a.transaction_id = st.transaction_id
JOIN sys.dm_exec_sessions AS s ON s.session_id = st.session_id
OUTER APPLY (
    SELECT SUM(database_transaction_log_bytes_used) AS LogBytes
    FROM sys.dm_tran_database_transactions
    WHERE transaction_id = st.transaction_id
) AS l
OUTER APPLY (
    SELECT TOP (1) most_recent_sql_handle
    FROM sys.dm_exec_connections
    WHERE session_id = s.session_id
    ORDER BY connect_time
) AS c
OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS t
WHERE st.is_user_transaction = 1
    AND s.is_user_process = 1
    AND s.session_id <> @@SPID
ORDER BY a.transaction_begin_time, a.transaction_id;
