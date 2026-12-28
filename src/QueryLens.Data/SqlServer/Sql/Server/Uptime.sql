-- Both times are server local, so the difference does not depend on the client's clock.
SELECT /*querylens*/ DATEDIFF_BIG(SECOND, sqlserver_start_time, SYSDATETIME())
FROM sys.dm_os_sys_info;
