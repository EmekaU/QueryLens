namespace QueryLens.Data.Models;

/// <summary>What a session is held up by at the moment it was read, not over its whole run.</summary>
public enum SlowReason
{
    Idle,
    OnCpu,
    WaitingForCpu,
    Lock,
    MemoryGrant,
    Disk,
    LogWrite,
    Latch,
    Parallelism,
    Client,
    OtherWait
}
