-- Server-wide. Without VIEW ANY DEFINITION some databases may be missing.
-- type 1 is the transaction log; everything else counts as data.
SELECT /*querylens*/
    d.name AS Name,
    SUM(CASE WHEN f.type <> 1 THEN CAST(f.size AS bigint) ELSE 0 END) * 8192 AS DataBytes,
    SUM(CASE WHEN f.type = 1 THEN CAST(f.size AS bigint) ELSE 0 END) * 8192 AS LogBytes
FROM sys.master_files AS f
JOIN sys.databases AS d ON d.database_id = f.database_id
GROUP BY d.name
ORDER BY SUM(CAST(f.size AS bigint)) DESC;
