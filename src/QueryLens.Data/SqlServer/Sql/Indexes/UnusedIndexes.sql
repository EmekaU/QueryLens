-- Current database only: nonclustered indexes with no reads since SQL Server started.
-- Primary keys and unique indexes are left out because they enforce rules even when nothing reads them.
SELECT /*querylens*/
    sc.name AS SchemaName,
    t.name AS TableName,
    i.name AS IndexName,
    ISNULL(u.user_updates, 0) AS Writes,
    ISNULL(p.used_pages, 0) * 8192 AS SizeBytes
FROM sys.indexes AS i
JOIN sys.tables AS t ON t.object_id = i.object_id
JOIN sys.schemas AS sc ON sc.schema_id = t.schema_id
LEFT JOIN sys.dm_db_index_usage_stats AS u
    ON u.database_id = DB_ID() AND u.object_id = i.object_id AND u.index_id = i.index_id
OUTER APPLY (
    SELECT SUM(used_page_count) AS used_pages
    FROM sys.dm_db_partition_stats
    WHERE object_id = i.object_id AND index_id = i.index_id
) AS p
WHERE t.is_ms_shipped = 0
    AND i.type IN (2, 6) -- nonclustered, including columnstore
    AND i.is_primary_key = 0
    AND i.is_unique = 0
    AND i.is_unique_constraint = 0
    AND i.is_disabled = 0
    AND i.is_hypothetical = 0
    AND ISNULL(u.user_seeks, 0) + ISNULL(u.user_scans, 0) + ISNULL(u.user_lookups, 0) = 0
ORDER BY Writes DESC, SizeBytes DESC;
