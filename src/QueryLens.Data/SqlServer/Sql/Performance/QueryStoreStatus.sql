-- Current database only. State is OFF, READ_ONLY, READ_WRITE or ERROR.
-- Databases such as master have no options row at all, which counts as off.
SELECT /*querylens*/
    ISNULL(o.actual_state_desc, N'OFF') AS State,
    ISNULL(o.wait_stats_capture_mode_desc, N'OFF') AS WaitCaptureMode
FROM (SELECT 1 AS one) AS d
LEFT JOIN sys.database_query_store_options AS o ON 1 = 1;
