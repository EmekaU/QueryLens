namespace QueryLens.History;

public static class HistoryCoverage
{
    // Totals are read about once a minute, so the ends of a range can't be expected to line up exactly.
    private static readonly TimeSpan EdgeSlack = TimeSpan.FromSeconds(90);

    /// <summary>Whether recorded totals reach across the whole range, give or take a reading at each end.</summary>
    public static bool CoversRange(IEnumerable<Period> periods, DateTimeOffset from, DateTimeOffset to)
    {
        // On a short range the allowances must not meet in the middle, or nothing recorded would count as covered.
        var slack = TimeSpan.FromTicks(Math.Min(EdgeSlack.Ticks, (to - from).Ticks / 4));
        return Covers(periods, from + slack, to - slack);
    }

    public static bool Covers(IEnumerable<Period> periods, DateTimeOffset from, DateTimeOffset to)
    {
        var cursor = from;
        foreach (var p in periods.OrderBy(p => p.From))
        {
            if (p.To <= cursor) continue;
            if (p.From > cursor) return false;
            cursor = p.To;
            if (cursor >= to) return true;
        }
        return cursor >= to;
    }
}
