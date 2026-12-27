using QueryLens.Data.Models;

namespace QueryLens.Data.SqlServer.Queries;

/// <summary>
/// Index and statistics queries for the current database. The caller owns the adapter and must connect it first.
/// Missing and unused results reset when SQL Server restarts, so show them with the server uptime.
/// </summary>
public sealed class IndexQueries
{
    private readonly IAdapter _adapter;

    public IndexQueries(IAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        _adapter = adapter;
    }

    /// <summary>Suggested indexes, highest estimated benefit first. Requires permission to view server state.</summary>
    public Task<IReadOnlyList<MissingIndex>> GetMissingIndexesAsync(
        int top = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        return _adapter.QueryAsync<MissingIndex>(
            SqlScripts.Load("Indexes.MissingIndexes"), new { Top = top }, cancellationToken);
    }

    /// <summary>Indexes with no reads, most written first. Requires permission to view server state.</summary>
    public Task<IReadOnlyList<UnusedIndex>> GetUnusedIndexesAsync(CancellationToken cancellationToken = default) =>
        _adapter.QueryAsync<UnusedIndex>(
            SqlScripts.Load("Indexes.UnusedIndexes"), cancellationToken: cancellationToken);

    /// <summary>
    /// Statistics with the most changes since their last update.
    /// Tables the login cannot read are left out without an error.
    /// </summary>
    public Task<IReadOnlyList<StatisticsHealth>> GetStatisticsHealthAsync(
        int top = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        return _adapter.QueryAsync<StatisticsHealth>(
            SqlScripts.Load("Indexes.StatisticsHealth"), new { Top = top }, cancellationToken);
    }
}
