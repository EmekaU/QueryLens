using QueryLens.Data.Models;

namespace QueryLens.Data.Diagnostics;

public static class SlowReasons
{
    public static SlowReason For(string status, string? waitType, int? blockingSessionId)
    {
        var wait = waitType ?? "";

        // A known wait type says more than the blocker id, so wait types are checked first.
        if (wait.StartsWith("LCK_", StringComparison.Ordinal))
            return SlowReason.Lock;
        if (wait == "RESOURCE_SEMAPHORE")
            return SlowReason.MemoryGrant;
        if (wait.StartsWith("PAGEIOLATCH_", StringComparison.Ordinal) || wait is "IO_COMPLETION" or "ASYNC_IO_COMPLETION")
            return SlowReason.Disk;
        if (wait == "WRITELOG")
            return SlowReason.LogWrite;
        if (wait.StartsWith("PAGELATCH_", StringComparison.Ordinal))
            return SlowReason.Latch;
        if (wait.StartsWith("CX", StringComparison.Ordinal))
            return SlowReason.Parallelism;
        // The server has results ready and the application is not reading them fast enough.
        if (wait == "ASYNC_NETWORK_IO")
            return SlowReason.Client;
        if (wait == "SOS_SCHEDULER_YIELD")
            return SlowReason.WaitingForCpu;
        // -2 (orphaned distributed transaction) and -3 (deferred recovery) hold locks.
        // -4 and -5 mean a latch owner is unknown, which is not lock contention.
        if (blockingSessionId is > 0 or -2 or -3)
            return SlowReason.Lock;
        if (wait.Length > 0)
            return SlowReason.OtherWait;

        return status switch
        {
            "running" => SlowReason.OnCpu,
            "runnable" => SlowReason.WaitingForCpu,
            "sleeping" or "dormant" => SlowReason.Idle,
            _ => SlowReason.OtherWait
        };
    }
}
