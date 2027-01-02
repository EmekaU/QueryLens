using QueryLens.Data.Models;

namespace QueryLens.History;

/// <summary>Statement totals read from the server at one moment.</summary>
public sealed record CounterReading(DateTime ServerTime, IReadOnlyList<QueryCounter> Queries,
    IReadOnlyList<WaitStat> Waits, bool Masked);

public sealed record Period(DateTimeOffset From, DateTimeOffset To);

/// <summary>One request, seen in one or more samples.</summary>
public sealed record RecordedRequest(DateTimeOffset FirstSeen, DateTimeOffset LastSeen, int SessionId,
    string? DatabaseName, string? Application, string? LoginName, long? LongestElapsedMilliseconds,
    int? BlockedBy, string Waits, string? SqlText, string QueryHashes = "");

/// <summary>The requests that ran one query, newest first.</summary>
public sealed record RequestEvidence(IReadOnlyList<RecordedRequest> Requests, bool IsLimited);

/// <summary>A query that was in a deadlock, kept because the plan it came from can leave the server's cache.</summary>
public sealed record DeadlockLink(DateTime OccurredUtc, string? DatabaseName, string QueryHash);

public sealed record RecordedQuery(string? DatabaseName, long Executions, long CpuMicroseconds,
    long DurationMicroseconds, long LogicalReads, string? SqlText, double PeakPerMinute, string Statement = "", int? MaxDop = null);

public sealed record RecordedWait(string WaitType, long Milliseconds, long Tasks);

/// <summary>Counts across all stored requests overlapping a two-minute bucket, independent of detail-row limits.</summary>
public sealed record TimelineBucket(DateTimeOffset From, DateTimeOffset To, long Requests, long Blocked, bool IsRecorded);

/// <summary>Work the server did while nothing was recording: how much is known, not when inside the gap.</summary>
public sealed record UnrecordedWork(DateTimeOffset From, DateTimeOffset To, long Executions, long CpuMicroseconds);

public sealed record HistoryReport(IReadOnlyList<Period> Recorded, IReadOnlyList<Period> Gaps,
    IReadOnlyList<RecordedRequest> Requests, IReadOnlyList<RecordedQuery> Queries,
    IReadOnlyList<RecordedWait> Waits, IReadOnlyList<UnrecordedWork> Unrecorded, bool IsLimited)
{
    /// <summary>Intervals between successful counter readings, not merely live sampling coverage.</summary>
    public IReadOnlyList<Period> CounterCoverage { get; init; } = [];
}

/// <summary>An N+1 seen in a time range. Rows and Runs are from the largest case.</summary>
public sealed record RecordedPattern(string Database, string ParentKey, string ChildKey, string ParentSql, string ChildSql,
    long Times, long Rows, int Runs, DateTimeOffset LastSeen);
