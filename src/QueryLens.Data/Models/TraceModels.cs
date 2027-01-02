namespace QueryLens.Data.Models;

/// <summary>One call a connection made while tracing. The SQL is masked unless masking was off.</summary>
public sealed record TracedCall(int SessionId, long Sequence, DateTime At, long Rows, string Shape, string Sql);

/// <summary>
/// What the trace holds right now. Held counts its events, including ones left out of Calls;
/// Processed counts every event since it started.
/// </summary>
public sealed record TraceBatch(IReadOnlyList<TracedCall> Calls, int Held, long Processed);

/// <summary>One case of a query that returned rows, followed on the same connection by another run about once for each.</summary>
public sealed record NPlusOneMatch(DateTime At, string ParentShape, string ParentSql, string ChildShape, string ChildSql,
    long Rows, int Runs);
