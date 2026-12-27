using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;

namespace QueryLens.Data.SqlServer.Queries;

/// <summary>
/// Performance queries. The caller owns the adapter and must connect it first.
/// </summary>
public sealed class PerformanceQueries
{
    private readonly IAdapter _adapter;
    private readonly bool _maskSqlText;

    /// <param name="maskSqlText">Hides values in SQL text. Turn off only where seeing real data is acceptable.</param>
    public PerformanceQueries(IAdapter adapter, bool maskSqlText = true)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        _adapter = adapter;
        _maskSqlText = maskSqlText;
    }

    private string? Mask(string? sql) => _maskSqlText ? SqlTextMasker.Mask(sql) : sql;

    /// <summary>Requires permission to view server state.</summary>
    public async Task<IReadOnlyList<MemoryGrant>> GetMemoryGrantsAsync(
        CancellationToken cancellationToken = default)
    {
        var rows = await _adapter
            .QueryAsync<MemoryGrant>(
                SqlScripts.Load("Performance.MemoryGrants"), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(g => g with { SqlText = Mask(g.SqlText) }).ToList();
    }

    /// <summary>Requires permission to view server state.</summary>
    public Task<IReadOnlyList<WaitStat>> GetWaitStatsAsync(CancellationToken cancellationToken = default) =>
        _adapter.QueryAsync<WaitStat>(
            SqlScripts.Load("Performance.WaitStats"), cancellationToken: cancellationToken);

    /// <summary>
    /// The top statements by total CPU, total duration and average duration, in one list to sort and filter.
    /// Requires permission to view server state.
    /// </summary>
    public async Task<IReadOnlyList<QueryStat>> GetTopQueriesAsync(
        int top = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        var rows = await _adapter
            .QueryAsync<QueryStat>(
                SqlScripts.Load("Performance.TopQueries"), new { Top = top }, cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(q => q with { SqlText = Mask(q.SqlText) }).ToList();
    }

    /// <summary>Check this before <see cref="GetQueryHistoryAsync"/>: history is empty when Query Store is off.</summary>
    public async Task<QueryStoreStatus> GetQueryStoreStatusAsync(CancellationToken cancellationToken = default)
    {
        var rows = await _adapter
            .QueryAsync<QueryStoreStatus>(
                SqlScripts.Load("Performance.QueryStoreStatus"), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return rows.Single();
    }

    /// <summary>
    /// Slowest statements by total duration in the current database, with what they waited on.
    /// Requires SQL Server 2017 or later and permission to view database state.
    /// </summary>
    public async Task<IReadOnlyList<QueryHistory>> GetQueryHistoryAsync(
        int hours = 24, int top = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hours);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);

        var rows = await _adapter
            .QueryAsync<QueryHistoryRow>(
                SqlScripts.Load("Performance.QueryHistory"), new { Hours = hours, Top = top }, cancellationToken)
            .ConfigureAwait(false);

        // One row per wait category; GroupBy keeps the order the server sorted them in.
        return rows
            .GroupBy(r => r.QueryId)
            .Select(g =>
            {
                var first = g.First();
                var waits = g
                    .Where(r => r.WaitCategory is not null)
                    .Select(r => new QueryWait(r.WaitCategory!, r.WaitMilliseconds ?? 0))
                    .ToList();
                return new QueryHistory(
                    first.QueryId, first.QueryHash, first.Executions,
                    first.TotalDurationMilliseconds, first.TotalCpuMilliseconds, Mask(first.SqlText)!, waits);
            })
            .ToList();
    }

    private sealed record QueryHistoryRow(
        long QueryId,
        string QueryHash,
        long Executions,
        long TotalDurationMilliseconds,
        long TotalCpuMilliseconds,
        string SqlText,
        string? WaitCategory,
        long? WaitMilliseconds);

    public Task<IReadOnlyList<ServerSetting>> GetServerSettingsAsync(
        CancellationToken cancellationToken = default) =>
        _adapter.QueryAsync<ServerSetting>(
            SqlScripts.Load("Performance.ServerSettings"), cancellationToken: cancellationToken);

    public Task<IReadOnlyList<DatabaseSetting>> GetCurrentDatabaseSettingsAsync(
        CancellationToken cancellationToken = default) =>
        _adapter.QueryAsync<DatabaseSetting>(
            SqlScripts.Load("Performance.DatabaseSettings"), cancellationToken: cancellationToken);

    /// <summary>Requires permission to view server state.</summary>
    public async Task<ServerHardware> GetHardwareAsync(CancellationToken cancellationToken = default)
    {
        var rows = await _adapter
            .QueryAsync<ServerHardware>(
                SqlScripts.Load("Performance.Hardware"), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return rows.Single();
    }
}
