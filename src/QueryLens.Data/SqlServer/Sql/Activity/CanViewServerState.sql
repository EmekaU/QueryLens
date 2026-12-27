-- Without this permission the activity views show only your own session, with no error.
-- The PERFORMANCE permission exists from SQL Server 2022; older versions return null for it.
SELECT /*querylens*/ CAST(CASE
    WHEN HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE') = 1 THEN 1
    WHEN HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER PERFORMANCE STATE') = 1 THEN 1
    ELSE 0
END AS bit);
