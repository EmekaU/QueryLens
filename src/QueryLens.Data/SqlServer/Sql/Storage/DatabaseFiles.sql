-- Current database only. UsedBytes is null where SQL Server cannot report it.
SELECT /*querylens*/
    name AS Name,
    type_desc AS Type,
    physical_name AS PhysicalPath,
    CAST(size AS bigint) * 8192 AS SizeBytes,
    CAST(FILEPROPERTY(name, 'SpaceUsed') AS bigint) * 8192 AS UsedBytes
FROM sys.database_files
ORDER BY type, file_id;
