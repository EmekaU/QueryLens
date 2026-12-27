-- Current database only. A MAXDOP of 0 here means the server setting applies.
SELECT
    name AS Name,
    CAST(value AS nvarchar(128)) AS Value
FROM sys.database_scoped_configurations
ORDER BY name;
