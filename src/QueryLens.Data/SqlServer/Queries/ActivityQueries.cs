using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;

namespace QueryLens.Data.SqlServer.Queries;

/// <summary>
/// Live activity across the server. The caller owns the adapter and must connect it first.
/// Check <see cref="CanViewServerStateAsync"/> first: without that permission, results are incomplete.
/// </summary>
public sealed class ActivityQueries
{
    private readonly IAdapter _adapter;

    /// <param name="maskSqlText">Hides values in SQL text. Turn off only where seeing real data is acceptable.</param>
    public ActivityQueries(IAdapter adapter, bool maskSqlText = true)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        _adapter = adapter;
        MaskSqlText = maskSqlText;
    }

    /// <summary>Applies to queries started after it is set.</summary>
    public bool MaskSqlText { get; set; }

    private string? Mask(string? sql) => MaskSqlText ? SqlTextMasker.Mask(sql) : sql;

    private async Task<IReadOnlyList<T>> QueryMaskedAsync<T>(
        string script, Func<T, T> mask, object? parameters, CancellationToken cancellationToken)
    {
        var rows = await _adapter
            .QueryAsync<T>(SqlScripts.Load(script), parameters, cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(mask).ToList();
    }

    public async Task<bool> CanViewServerStateAsync(CancellationToken cancellationToken = default) =>
        await _adapter
            .ExecuteScalarAsync<bool>(
                SqlScripts.Load("Activity.CanViewServerState"), cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public Task<IReadOnlyList<ActiveSession>> GetActiveSessionsAsync(
        bool includeIdle = false, CancellationToken cancellationToken = default, int top = 500)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        return QueryMaskedAsync<ActiveSession>(
            "Activity.ActiveSessions", s => s with { SqlText = Mask(s.SqlText), SentText = Mask(s.SentText) },
            new { IncludeIdle = includeIdle, Top = top }, cancellationToken);
    }

    public async Task<IReadOnlyList<BlockingNode>> GetBlockingChainsAsync(
        CancellationToken cancellationToken = default)
    {
        var sessions = await QueryMaskedAsync<BlockingSession>(
                "Activity.Blocking", s => s with { SqlText = Mask(s.SqlText) }, null, cancellationToken)
            .ConfigureAwait(false);
        return BlockingChain.Build(sessions);
    }

    /// <summary>Open user transactions, oldest first.</summary>
    public Task<IReadOnlyList<OpenTransaction>> GetOpenTransactionsAsync(
        int top = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        return QueryMaskedAsync<OpenTransaction>(
            "Activity.OpenTransactions", t => t with { SqlText = Mask(t.SqlText) },
            new { Top = top }, cancellationToken);
    }

    public Task<IReadOnlyList<OperationProgress>> GetOperationProgressAsync(
        CancellationToken cancellationToken = default) =>
        _adapter.QueryAsync<OperationProgress>(
            SqlScripts.Load("Activity.OperationProgress"), cancellationToken: cancellationToken);

    public Task<IReadOnlyList<TempDbUsage>> GetTempDbUsageAsync(CancellationToken cancellationToken = default) =>
        _adapter.QueryAsync<TempDbUsage>(
            SqlScripts.Load("Activity.TempDbUsage"), cancellationToken: cancellationToken);
}
