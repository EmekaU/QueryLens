-- SQL Server reports progress only for some commands, such as backup, restore and index reorganize.
SELECT /*querylens*/
    CAST(session_id AS int) AS SessionId,
    command AS Command,
    DB_NAME(database_id) AS DatabaseName,
    CAST(percent_complete AS float) AS PercentComplete,
    CAST(total_elapsed_time AS bigint) AS ElapsedMilliseconds,
    estimated_completion_time AS RemainingMilliseconds
FROM sys.dm_exec_requests
WHERE percent_complete > 0
ORDER BY total_elapsed_time DESC;
