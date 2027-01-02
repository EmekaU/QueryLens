namespace QueryLens.Desktop.ViewModels;

/// <summary>One query in the list, whichever place its numbers came from.</summary>
public sealed record QueryListRow(string Database, string Hash, string Sql, long Calls, double CpuMilliseconds,
    double ElapsedMilliseconds, long PageReads, long? MemoryBytes, Measurements Details)
{
    /// <summary>Set for recorded queries, which say which statement they were.</summary>
    public string Statement { get; init; } = "";
    public int? MaxDop { get; init; }
    public bool IsChatty { get; init; }
    /// <summary>Set when a trace saw it run once for each row of another query.</summary>
    public bool IsNPlusOne { get; init; }
    public bool HasDeadlock { get; init; }

    public string Flag => string.Join(" · ", new[] { IsNPlusOne ? "N+1" : null, IsChatty ? "Chatty" : null, HasDeadlock ? "Deadlock" : null }.OfType<string>());
    public string Preview => Display.Preview(Sql);
    public double AverageCpu => Calls > 0 ? CpuMilliseconds / Calls : 0;
    public double AverageElapsed => Calls > 0 ? ElapsedMilliseconds / Calls : 0;
    public string Cpu => Display.Duration(CpuMilliseconds);
    public string Elapsed => Display.Duration(ElapsedMilliseconds);
    public string Average => Display.Duration(AverageElapsed);
    public string Reads => PageReads.ToString("N0");
    public string Memory => Display.Bytes(MemoryBytes);

    public static QueryListRow Cached(QueryRow q) => new(q.Database, HashOf(q.Identity), q.Sql, q.Calls,
        q.Source.TotalCpuMilliseconds, q.Source.TotalDurationMilliseconds, q.Source.TotalLogicalReads, q.Source.TotalUsedMemoryBytes, q.Details) { MaxDop = q.Source.MaxDop };

    public static QueryListRow Stored(HistoryRow q, string database) => new(database, HashOf(q.Source.QueryHash), q.Sql, q.Calls,
        q.Source.TotalCpuMilliseconds, q.Source.TotalDurationMilliseconds, q.Source.TotalLogicalReads, q.Source.TotalUsedMemoryBytes, q.Details) { MaxDop = q.Source.MaxDop };

    public static QueryListRow Recorded(RecordedQueryRow q)
    {
        var hash = HashOf(q.Source.Statement[(q.Source.Statement.IndexOf(':') + 1)..]);
        return new(q.Database, hash, q.Sql, q.Calls, q.Source.CpuMicroseconds / 1000d, q.Source.DurationMicroseconds / 1000d,
            q.Source.LogicalReads, null, q.Details(hash)) { Statement = q.Source.Statement, MaxDop = q.Source.MaxDop };
    }

    // Statements without a fingerprint can't be matched with anything else.
    public static string HashOf(string value) => value.Length > 18 || value == "0x0000000000000000" ? "" : value;

    // The measurements follow from these, and lists are only replaced when rows differ.
    public bool Equals(QueryListRow? other) => other is not null && Database == other.Database && Hash == other.Hash && Sql == other.Sql
        && Calls == other.Calls && CpuMilliseconds == other.CpuMilliseconds && ElapsedMilliseconds == other.ElapsedMilliseconds
        && PageReads == other.PageReads && MemoryBytes == other.MemoryBytes && Flag == other.Flag && MaxDop == other.MaxDop;
    public override int GetHashCode() => HashCode.Combine(Database, Hash, Sql, Calls);
}
