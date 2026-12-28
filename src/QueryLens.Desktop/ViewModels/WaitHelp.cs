namespace QueryLens.Desktop.ViewModels;

/// <summary>Plain-language meanings of SQL Server wait types.</summary>
public static class WaitHelp
{
    public static string Describe(string wait) => wait switch
    {
        "SOS_SCHEDULER_YIELD" => "A query used its turn on the CPU and is waiting for the next one. A lot of this points to a busy CPU.",
        "CXCONSUMER" => "Part of a parallel query is waiting for another part to hand it rows. Usually harmless.",
        "CXPACKET" => "Parts of a parallel query are waiting on each other, often because the work is split unevenly.",
        "CXSYNC_PORT" or "CXSYNC_CONSUMER" => "Parts of a parallel query are waiting to get in step with each other.",
        "RESOURCE_SEMAPHORE" => "A query is queuing for memory before it can start.",
        "THREADPOOL" => "The server has run out of workers, so new work has to queue. This is serious.",
        "BPSORT" or "HTBUILD" or "HTDELETE" or "HTREPARTITION" => "Parts of a parallel query are waiting for each other while sorting or joining rows in batches.",
        "WRITELOG" => "Waiting for changes to be saved to the transaction log on disk.",
        "IO_COMPLETION" => "Waiting for a disk read or write, such as sorting that overflowed to disk.",
        "ASYNC_IO_COMPLETION" => "Waiting for a large disk operation, such as a backup or file growth.",
        "ASYNC_NETWORK_IO" => "SQL Server is waiting for the application to take the results.",
        "PREEMPTIVE_OS_FLUSHFILEBUFFERS" => "Waiting for the operating system to finish writing to disk.",
        "PREEMPTIVE_OS_QUERYREGISTRY" => "Waiting on the operating system to look up a setting.",
        "RESERVED_MEMORY_ALLOCATION_EXT" => "Handing out memory a query already reserved. Usually harmless.",
        "MEMORY_ALLOCATION_EXT" => "Getting memory from the operating system. Usually harmless.",
        _ when wait.StartsWith("LCK_M_S", StringComparison.Ordinal) => "Waiting to read something another query has locked.",
        _ when wait.StartsWith("LCK_M_U", StringComparison.Ordinal) => "Waiting to check a row before changing it, because another query has it locked.",
        _ when wait.StartsWith("LCK_M_X", StringComparison.Ordinal) => "Waiting to change something another query has locked.",
        _ when wait.StartsWith("LCK_", StringComparison.Ordinal) => "Waiting for another query to release a lock.",
        _ when wait.StartsWith("PAGEIOLATCH_", StringComparison.Ordinal) => "Waiting for data to be read from disk into memory.",
        _ when wait.StartsWith("PAGELATCH_", StringComparison.Ordinal) => "Queries are competing for the same page in memory, often many inserts in one spot or heavy tempdb use.",
        _ when wait.StartsWith("LATCH_", StringComparison.Ordinal) => "Waiting for access to an internal structure that another task is using.",
        _ when wait.StartsWith("PREEMPTIVE_", StringComparison.Ordinal) => "Waiting on something outside SQL Server, in the operating system.",
        _ when wait.StartsWith("HADR_", StringComparison.Ordinal) => "Related to keeping availability group copies in step.",
        _ => "No plain description yet. Search Microsoft's wait type documentation for this name."
    };
}
