-- Current database only, most changed first. LastUpdated is converted to UTC with the server's current offset.
SELECT /*querylens*/ TOP (@Top)
    sc.name AS SchemaName,
    t.name AS TableName,
    s.name AS StatisticsName,
    DATEADD(MINUTE, DATEDIFF(MINUTE, SYSDATETIME(), SYSUTCDATETIME()), p.last_updated) AS LastUpdatedUtc,
    p.rows AS Rows,
    p.rows_sampled AS RowsSampled,
    p.modification_counter AS RowsModified
FROM sys.stats AS s
JOIN sys.tables AS t ON t.object_id = s.object_id
JOIN sys.schemas AS sc ON sc.schema_id = t.schema_id
CROSS APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) AS p
WHERE t.is_ms_shipped = 0
ORDER BY p.modification_counter DESC, p.last_updated;
