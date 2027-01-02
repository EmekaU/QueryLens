-- Azure SQL Database (engine edition 5) has no server-wide event sessions.
SELECT CAST(CASE WHEN SERVERPROPERTY('EngineEdition') <> 5
    AND HAS_PERMS_BY_NAME(NULL, NULL, 'ALTER ANY EVENT SESSION') = 1
    AND HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE') = 1 THEN 1 ELSE 0 END AS bit);
