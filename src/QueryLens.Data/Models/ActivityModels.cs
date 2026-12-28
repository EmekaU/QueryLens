using QueryLens.Data.Diagnostics;

namespace QueryLens.Data.Models;

public sealed record ActiveSession(
    int SessionId,
    string LoginName,
    string? HostName,
    string? ProgramName,
    string? DatabaseName,
    string Status,
    string? Command,
    string? WaitType,
    long? WaitMilliseconds,
    string? WaitResource,
    int? BlockingSessionId,
    int? Dop,
    long? RequestedMemoryBytes,
    long? GrantedMemoryBytes,
    DateTime? StartTime,
    int OpenTransactionCount,
    long CpuMilliseconds,
    long Reads,
    long Writes,
    long? ElapsedMilliseconds,
    string? SqlText,
    string? SentText,
    string? QueryHash = null)
{
    public SlowReason Reason => SlowReasons.For(Status, WaitType, BlockingSessionId);
}

/// <summary>A session that is blocked, blocking, or both.</summary>
public sealed record BlockingSession(
    int SessionId,
    int? BlockingSessionId,
    string? LoginName,
    string? DatabaseName,
    string? Status,
    string? WaitType,
    long? WaitMilliseconds,
    string? WaitResource,
    string? SqlText);

public sealed record OpenTransaction(
    long TransactionId,
    int SessionId,
    string LoginName,
    string? DatabaseName,
    string SessionStatus,
    long AgeSeconds,
    long? LogBytes,
    string? SqlText);

public sealed record OperationProgress(
    int SessionId,
    string Command,
    string? DatabaseName,
    double PercentComplete,
    long ElapsedMilliseconds,
    long RemainingMilliseconds);

public sealed record TempDbUsage(
    int SessionId,
    string LoginName,
    string? ProgramName,
    long UserObjectBytes,
    long InternalObjectBytes);

/// <summary>A session and the sessions waiting directly on it.</summary>
public sealed record BlockingNode(BlockingSession Session, IReadOnlyList<BlockingNode> Blocked);
