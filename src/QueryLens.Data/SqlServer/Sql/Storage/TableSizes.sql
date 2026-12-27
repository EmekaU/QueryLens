-- Current database only. index_id 0 or 1 is the table itself; higher values are nonclustered indexes.
-- DataBytes + IndexBytes + UnusedBytes = ReservedBytes.
SELECT /*querylens*/ TOP (@Top)
    s.name AS SchemaName,
    t.name AS TableName,
    SUM(CASE WHEN p.index_id IN (0, 1) THEN p.row_count ELSE 0 END) AS Rows,
    SUM(p.reserved_page_count) * 8192 AS ReservedBytes,
    SUM(CASE WHEN p.index_id IN (0, 1) THEN p.used_page_count ELSE 0 END) * 8192 AS DataBytes,
    SUM(CASE WHEN p.index_id > 1 THEN p.used_page_count ELSE 0 END) * 8192 AS IndexBytes,
    SUM(p.reserved_page_count - p.used_page_count) * 8192 AS UnusedBytes
FROM sys.tables AS t
JOIN sys.schemas AS s ON s.schema_id = t.schema_id
JOIN sys.dm_db_partition_stats AS p ON p.object_id = t.object_id
WHERE t.is_ms_shipped = 0
GROUP BY s.name, t.name
ORDER BY ReservedBytes DESC;
