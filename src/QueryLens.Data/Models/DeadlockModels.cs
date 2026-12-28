namespace QueryLens.Data.Models;

/// <summary>One side of a deadlock. Statement is what was running; SentText is what the client sent.</summary>
public sealed record DeadlockProcess(int SessionId, bool IsVictim, string? DatabaseName, string? Application,
    string? LoginName, string? LockMode, long? WaitMilliseconds, string? IsolationLevel, string? Statement, string? SentText)
{
    /// <summary>Where each statement of the stack sits, for finding the query it was.</summary>
    public IReadOnlyList<DeadlockFrame> Frames { get; init; } = [];
    /// <summary>Fingerprints of those statements, as far as their plans are still cached.</summary>
    public IReadOnlyList<string> QueryHashes { get; init; } = [];
}

public sealed record DeadlockFrame(string SqlHandle, int StartOffset);

/// <summary>Something that was fought over, with who held it and who wanted it.</summary>
public sealed record DeadlockResource(string Kind, string? ObjectName, string? IndexName,
    IReadOnlyList<DeadlockLock> Holders, IReadOnlyList<DeadlockLock> Waiters);

public sealed record DeadlockLock(int SessionId, string? Mode);

public sealed record Deadlock(DateTime OccurredUtc, IReadOnlyList<DeadlockProcess> Processes,
    IReadOnlyList<DeadlockResource> Resources);

/// <summary>Deadlocks newest first, and how many reports could not be read.</summary>
public sealed record DeadlockList(IReadOnlyList<Deadlock> Items, int Unreadable);
