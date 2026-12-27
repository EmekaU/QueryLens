namespace QueryLens.Data.Models;

public sealed record MemoryGrant(
    int SessionId,
    int Dop,
    long RequestedBytes,
    long? GrantedBytes,
    long? UsedBytes,
    long IdealBytes,
    long? WaitMilliseconds,
    string? SqlText);

public sealed record WaitStat(
    string WaitType,
    long WaitCount,
    long WaitMilliseconds,
    long MaxWaitMilliseconds,
    long SignalWaitMilliseconds,
    bool IsBackground);

public sealed record QueryStat(
    string? DatabaseName,
    string QueryHash,
    long Executions,
    long TotalCpuMilliseconds,
    long TotalDurationMilliseconds,
    long TotalLogicalReads,
    long TotalGrantedMemoryBytes,
    long TotalUsedMemoryBytes,
    long TotalSpilledPages,
    int MaxDop,
    DateTime LastExecution,
    string? SqlText)
{
    public double AverageCpuMilliseconds => (double)TotalCpuMilliseconds / Executions;
    public double AverageDurationMilliseconds => (double)TotalDurationMilliseconds / Executions;
}

public sealed record ServerSetting(string Name, long ConfiguredValue, long RunningValue, string Description);

public sealed record DatabaseSetting(string Name, string? Value);

public sealed record ServerHardware(int LogicalCpus, int Schedulers, long PhysicalMemoryBytes);

public sealed record QueryStoreStatus(string State, string WaitCaptureMode);

public sealed record QueryWait(string Category, long Milliseconds);

/// <summary>A statement's recent history. Waits are largest first.</summary>
public sealed record QueryHistory(
    long QueryId,
    string QueryHash,
    long Executions,
    long TotalDurationMilliseconds,
    long TotalCpuMilliseconds,
    string SqlText,
    IReadOnlyList<QueryWait> Waits);
