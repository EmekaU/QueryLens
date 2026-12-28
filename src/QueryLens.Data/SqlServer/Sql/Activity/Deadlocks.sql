-- Reads the files of system_health, the Extended Events session SQL Server runs by default.
-- Nothing on the server is created or changed. Needs permission to view server state; SQL Server 2017 or later.
SELECT /*querylens*/ TOP (@Top)
    timestamp_utc AS OccurredUtc,
    event_data AS Report
FROM sys.fn_xe_file_target_read_file(N'system_health*.xel', NULL, NULL, NULL)
WHERE object_name = N'xml_deadlock_report'
  AND (@From IS NULL OR timestamp_utc >= @From)
  AND (@To IS NULL OR timestamp_utc <= @To)
ORDER BY timestamp_utc DESC;
