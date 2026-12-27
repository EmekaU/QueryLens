-- Free space on the drives that hold database files. Offline databases are skipped.
SELECT /*querylens*/ DISTINCT
    v.volume_mount_point AS MountPoint,
    v.total_bytes AS TotalBytes,
    v.available_bytes AS AvailableBytes
FROM sys.master_files AS f
JOIN sys.databases AS d ON d.database_id = f.database_id
CROSS APPLY sys.dm_os_volume_stats(f.database_id, f.file_id) AS v
WHERE d.state_desc = N'ONLINE';
