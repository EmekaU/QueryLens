-- Current database only. These are the optimizer's hints since SQL Server started, not instructions.
-- Score ranks them by estimated benefit: query cost x percent improvement x times it was wanted.
SELECT /*querylens*/ TOP (@Top)
    OBJECT_SCHEMA_NAME(d.object_id, d.database_id) AS SchemaName,
    OBJECT_NAME(d.object_id, d.database_id) AS TableName,
    d.equality_columns AS EqualityColumns,
    d.inequality_columns AS InequalityColumns,
    d.included_columns AS IncludedColumns,
    s.user_seeks AS Seeks,
    s.user_scans AS Scans,
    s.avg_user_impact AS ImpactPercent,
    s.avg_total_user_cost * (s.avg_user_impact / 100.0) * (s.user_seeks + s.user_scans) AS Score
FROM sys.dm_db_missing_index_details AS d
JOIN sys.dm_db_missing_index_groups AS g ON g.index_handle = d.index_handle
JOIN sys.dm_db_missing_index_group_stats AS s ON s.group_handle = g.index_group_handle
WHERE d.database_id = DB_ID()
ORDER BY Score DESC;
