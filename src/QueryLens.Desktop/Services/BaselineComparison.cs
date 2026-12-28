using QueryLens.Data.Models;

namespace QueryLens.Desktop.Services;

public enum ComparisonState { Compared, New, NotRun, Restarted }

/// <summary>Totals for some runs of one statement.</summary>
public sealed record Work(long Runs, long Reads, long DurationMicroseconds)
{
    public double? ReadsPerRun => Runs > 0 ? (double)Reads / Runs : null;
    public double? MillisecondsPerRun => Runs > 0 ? DurationMicroseconds / 1000d / Runs : null;
}

public sealed record QueryComparison(string Key, string? DatabaseName, string? SqlText, ComparisonState State,
    Work? Before, Work? Since);

/// <summary>
/// Sets what each statement did per run up to the baseline against what it has done per run since.
/// The plan cache keeps running totals, so "since" is the difference between two readings.
/// </summary>
public static class BaselineComparison
{
    public static IReadOnlyList<QueryComparison> Compare(Baseline baseline, IReadOnlyList<QueryCounter> current)
    {
        static Work Of(QueryCounter c) => new(c.Executions, c.LogicalReads, c.DurationMicroseconds);
        var saved = baseline.Queries.ToDictionary(q => q.StatementKey);
        var rows = new List<QueryComparison>();
        foreach (var now in current)
        {
            var found = saved.Remove(now.StatementKey, out var then);
            var before = then is null ? null : Of(then);
            QueryComparison Row(ComparisonState state, Work? since) =>
                new(now.StatementKey, now.DatabaseName, now.SqlText ?? then?.SqlText, state, before, since);

            // A plan cached after the baseline counts only new work: after a schema change, recompile or restart.
            if (now.Created > baseline.ServerTime)
                rows.Add(Row(found ? ComparisonState.Compared : ComparisonState.New, Of(now)));
            // Cached before the baseline but not in it: how much of it is new can't be known.
            else if (then is null) continue;
            // Lower totals mean some of its plans left the cache, so the difference would be wrong.
            else if (now.Executions < then.Executions)
                rows.Add(Row(ComparisonState.Restarted, null));
            else if (now.Executions == then.Executions)
                rows.Add(Row(ComparisonState.NotRun, null));
            else
                rows.Add(Row(ComparisonState.Compared, new(now.Executions - then.Executions,
                    Math.Max(0, now.LogicalReads - then.LogicalReads),
                    Math.Max(0, now.DurationMicroseconds - then.DurationMicroseconds))));
        }
        rows.AddRange(saved.Values.Select(then => new QueryComparison(
            then.StatementKey, then.DatabaseName, then.SqlText, ComparisonState.NotRun, Of(then), null)));
        return rows.OrderByDescending(r => r.Since?.DurationMicroseconds ?? -1)
            .ThenByDescending(r => r.Before?.DurationMicroseconds ?? 0).ToArray();
    }
}
