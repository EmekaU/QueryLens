namespace QueryLens.Desktop.ViewModels;

/// <summary>Query Store owns a matching query's whole range; never add overlapping cumulative totals.</summary>
public static class QueryHistoryMerge
{
    public static IReadOnlyList<QueryListRow> Combine(IReadOnlyList<QueryListRow> stored,
        IReadOnlyList<QueryListRow> recorded, string database)
    {
        var hashes = stored.Where(q => q.Hash.Length > 0).Select(q => q.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return stored.Concat(recorded.Where(q => stored.Count == 0 || !q.Database.Equals(database, StringComparison.OrdinalIgnoreCase)
                || (q.Hash.Length > 0 && !hashes.Contains(q.Hash)))
            .Select(q => q with { Details = q.Details with
            { Note = q.Details.Note + " Local recording only: totals may cover only part of the selected range." } })).ToArray();
    }
}
