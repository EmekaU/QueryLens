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
    double TotalCpuMilliseconds,
    double TotalDurationMilliseconds,
    long TotalLogicalReads,
    long TotalGrantedMemoryBytes,
    long TotalUsedMemoryBytes,
    long TotalSpilledPages,
    int MaxDop,
    DateTime LastExecutionUtc,
    string? SqlText,
    long TotalRows,
    double MaxDurationMilliseconds)
{
    public double AverageCpuMilliseconds => TotalCpuMilliseconds / Executions;
    public double AverageDurationMilliseconds => TotalDurationMilliseconds / Executions;
}

/// <summary>A statement's running totals since its plans were cached. Times are server time.</summary>
public sealed record QueryCounter(
    string StatementKey,
    string? DatabaseName,
    long Executions,
    long CpuMicroseconds,
    long DurationMicroseconds,
    long LogicalReads,
    DateTime Created,
    string? SqlText,
    int MaxDop = 0);

public sealed record ServerSetting(string Name, long ConfiguredValue, long RunningValue, string Description);

public sealed record DatabaseSetting(string Name, string? Value);

public sealed record ServerHardware(int LogicalCpus, int Schedulers, long PhysicalMemoryBytes);

public sealed record QueryStoreStatus(string State, string WaitCaptureMode);

public sealed record QueryWait(string Category, long Milliseconds);

/// <summary>A statement's totals over the Query Store intervals from CoveredFrom to CoveredTo. Waits are largest first.</summary>
public sealed record QueryHistory(
    long QueryId,
    string QueryHash,
    long Executions,
    double TotalDurationMilliseconds,
    double TotalCpuMilliseconds,
    long TotalLogicalReads,
    long TotalUsedMemoryBytes,
    DateTimeOffset CoveredFrom,
    DateTimeOffset CoveredTo,
    string SqlText,
    long TotalRows,
    double MaxDurationMilliseconds,
    IReadOnlyList<QueryWait> Waits,
    int MaxDop = 0);
