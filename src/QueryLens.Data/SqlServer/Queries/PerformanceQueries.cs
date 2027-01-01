using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;

namespace QueryLens.Data.SqlServer.Queries;

/// <summary>
/// Performance queries. The caller owns the adapter and must connect it first.
/// </summary>
public sealed class PerformanceQueries
{
    private readonly IAdapter _adapter;

    /// <param name="maskSqlText">Hides values in SQL text. Turn off only where seeing real data is acceptable.</param>
    public PerformanceQueries(IAdapter adapter, bool maskSqlText = true)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        _adapter = adapter;
        MaskSqlText = maskSqlText;
    }

    /// <summary>Applies to queries started after it is set.</summary>
    public bool MaskSqlText { get; set; }

    private string? Mask(string? sql) => MaskSqlText ? SqlTextMasker.Mask(sql) : sql;

    /// <summary>Requires permission to view server state.</summary>
    public async Task<IReadOnlyList<MemoryGrant>> GetMemoryGrantsAsync(
        CancellationToken cancellationToken = default, int top = 500)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        var rows = await _adapter
            .QueryAsync<MemoryGrant>(
                SqlScripts.Load("Performance.MemoryGrants"), new { Top = top }, cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(g => g with { SqlText = Mask(g.SqlText) }).ToList();
    }

    /// <summary>Requires permission to view server state.</summary>
    public Task<IReadOnlyList<WaitStat>> GetWaitStatsAsync(CancellationToken cancellationToken = default) =>
        _adapter.QueryAsync<WaitStat>(
            SqlScripts.Load("Performance.WaitStats"), cancellationToken: cancellationToken);

    /// <summary>
    /// The top statements by CPU, duration, executions, page reads and used memory, in one list to sort and filter.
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

    /// <summary>Totals to compare between readings. Requires permission to view server state.</summary>
    public async Task<IReadOnlyList<QueryCounter>> GetQueryCountersAsync(
        DateTime? since, CancellationToken cancellationToken = default)
    {
        var rows = await _adapter
            .QueryAsync<QueryCounter>(
                SqlScripts.Load("Performance.QueryCounters"), new { Since = since }, cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(q => q with { SqlText = Mask(q.SqlText) }).ToList();
    }

    /// <summary>The server's clock, in the same terms as its plan cache times.</summary>
    public async Task<DateTime> GetServerTimeAsync(CancellationToken cancellationToken = default) =>
        await _adapter.ExecuteScalarAsync<DateTime>("SELECT SYSDATETIME();", cancellationToken: cancellationToken)
            .ConfigureAwait(false);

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
    /// Statements that ran in a time range in the current database, with what they waited on.
    /// Requires SQL Server 2017 or later and permission to view database state.
    /// </summary>
    public async Task<IReadOnlyList<QueryHistory>> GetQueryHistoryAsync(
        DateTimeOffset from, DateTimeOffset to, int top = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(to, from);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);

        var rows = await _adapter
            .QueryAsync<QueryHistoryRow>(
                SqlScripts.Load("Performance.QueryHistory"), new { From = from, To = to, Top = top }, cancellationToken)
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
                    first.TotalDurationMilliseconds, first.TotalCpuMilliseconds, first.TotalLogicalReads,
                    first.TotalUsedMemoryBytes, first.CoveredFrom, first.CoveredTo, Mask(first.SqlText)!,
                    first.TotalRows, first.MaxDurationMilliseconds, waits, first.MaxDop);
            })
            .ToList();
    }

    private sealed record QueryHistoryRow(
        long QueryId,
        string QueryHash,
        long Executions,
        double TotalDurationMilliseconds,
        double TotalCpuMilliseconds,
        long TotalLogicalReads,
        long TotalUsedMemoryBytes,
        DateTimeOffset CoveredFrom,
        DateTimeOffset CoveredTo,
        string SqlText,
        long TotalRows,
        double MaxDurationMilliseconds,
        int MaxDop,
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
