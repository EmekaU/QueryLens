namespace QueryLens.History;

public static class HistoryCoverage
{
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
