namespace QueryLens.History;

/// <summary>How strict to be. MinimumRuns is per reading; MinimumReadings is how many must agree.</summary>
public sealed record NPlusOneLimits(int MinimumRuns = 10, int MinimumReadings = 2);

/// <summary>A query that looks to be run once for each row another query returned. Likely, never certain.</summary>
public sealed record NPlusOne(string? DatabaseName, string ChildStatement, string ParentStatement,
    string? ChildSql, string? ParentSql, int Readings, long ChildRuns, long ParentRuns, long ParentRows,
    long ChildDurationMicroseconds);

/// <summary>What one statement did between two readings.</summary>
public sealed class StatementReading
{
    public long Reading { get; set; }
    public string Statement { get; set; } = "";
    public string? DatabaseName { get; set; }
    public long Executions { get; set; }
    public long Returned { get; set; }
    public long Duration { get; set; }
}

/// <summary>
/// SQL Server's cached totals don't say which request ran a query, so this goes by the numbers: a
/// query run about as many times as a list query in the same database returned rows.
/// </summary>
public static class NPlusOneDetector
{
    private const int MaximumMicrosecondsPerRun = 3_000_000;
    // The child must run several times for each run of the parent, or two queries that merely
    // run together (one row, then one lookup) would match.
    private const int MinimumFanOut = 5;
    private const double Tolerance = 0.2;
    // Many lists can return the same number of rows. Only this many are compared with each lookup.
    private const int CandidatesPerChild = 20;
    private const int CandidatesExamined = 200;

    public sealed record Pair(string? DatabaseName, string Child, string Parent, int Readings, long ChildRuns,
        long ParentRuns, long ParentRows, long ChildDurationMicroseconds);

    public static IReadOnlyList<Pair> Find(IReadOnlyList<StatementReading> rows, NPlusOneLimits limits)
    {
        var matches = new Dictionary<(string Child, string Parent), (Pair Pair, double Error)>();
        foreach (var reading in rows.GroupBy(r => (r.Reading, r.DatabaseName)))
        {
            var parents = reading.Where(p => p.Executions > 0)
                .OrderBy(p => p.Returned).ThenBy(p => p.Statement, StringComparer.Ordinal).ToArray();
            var returned = parents.Select(p => p.Returned).ToArray();
            foreach (var child in reading.Where(c => c.Executions >= limits.MinimumRuns
                && c.Duration <= c.Executions * MaximumMicrosecondsPerRun))
                foreach (var parent in Closest(parents, returned, child))
                {
                    var error = Math.Abs(parent.Returned - child.Executions) / (double)child.Executions;
                    var key = (child.Statement, parent.Statement);
                    var (sum, errors) = matches.TryGetValue(key, out var found) ? found
                        : (new Pair(child.DatabaseName, child.Statement, parent.Statement, 0, 0, 0, 0, 0), 0d);
                    matches[key] = (sum with
                    {
                        Readings = sum.Readings + 1, ChildRuns = sum.ChildRuns + child.Executions,
                        ParentRuns = sum.ParentRuns + parent.Executions, ParentRows = sum.ParentRows + parent.Returned,
                        ChildDurationMicroseconds = sum.ChildDurationMicroseconds + child.Duration
                    }, errors + error);
                }
        }

        // One parent for each child: the one agreeing most often, then most closely.
        return matches.Values.Where(m => m.Pair.Readings >= limits.MinimumReadings)
            .GroupBy(m => m.Pair.Child)
            .Select(g => g.OrderByDescending(m => m.Pair.Readings).ThenBy(m => m.Error / m.Pair.Readings).First().Pair)
            .OrderByDescending(p => p.ChildDurationMicroseconds).ToArray();
    }

    /// <summary>The parents whose row counts are nearest the lookup's run count, from nearest outwards.</summary>
    private static IEnumerable<StatementReading> Closest(StatementReading[] parents, long[] returned, StatementReading child)
    {
        var above = Array.BinarySearch(returned, child.Executions);
        if (above < 0) above = ~above;
        var below = above - 1;
        for (int examined = 0, taken = 0; examined < CandidatesExamined && taken < CandidatesPerChild; examined++)
        {
            var up = above < returned.Length ? returned[above] - child.Executions : long.MaxValue;
            var down = below >= 0 ? child.Executions - returned[below] : long.MaxValue;
            if (Math.Min(up, down) > child.Executions * Tolerance) yield break;
            var parent = up <= down ? parents[above++] : parents[below--];
            if (parent.Statement == child.Statement || child.Executions < parent.Executions * MinimumFanOut) continue;
            taken++;
            yield return parent;
        }
    }
}
