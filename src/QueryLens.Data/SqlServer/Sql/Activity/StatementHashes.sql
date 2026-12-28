-- The query hash of each cached statement behind the given handles, to link a deadlock to its query.
-- Statements whose plan has left the cache are not found.
SELECT /*querylens*/ DISTINCT
    CONVERT(varchar(130), sql_handle, 1) AS SqlHandle,
    statement_start_offset AS StartOffset,
    CONVERT(varchar(18), query_hash, 1) AS QueryHash
FROM sys.dm_exec_query_stats
WHERE sql_handle IN @Handles;
