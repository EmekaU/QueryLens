-- Needed to judge whether MAXDOP and memory settings make sense.
SELECT /*querylens*/
    cpu_count AS LogicalCpus,
    scheduler_count AS Schedulers,
    physical_memory_kb * 1024 AS PhysicalMemoryBytes
FROM sys.dm_os_sys_info;
