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

    /// <summary>The latest deadlocks SQL Server recorded by itself, optionally between two UTC times. Requires permission to view server state.</summary>
    public async Task<DeadlockList> GetDeadlocksAsync(CancellationToken cancellationToken = default, int top = 50,
        DateTime? fromUtc = null, DateTime? toUtc = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        var rows = await _adapter
            .QueryAsync<DeadlockRow>(SqlScripts.Load("Activity.Deadlocks"), new { Top = top, From = fromUtc, To = toUtc }, cancellationToken)
            .ConfigureAwait(false);
        var mask = MaskSqlText;
        var items = rows
            .Select(r => DeadlockReport.Parse(r.OccurredUtc, r.Report, sql => mask ? SqlTextMasker.Mask(sql) : sql))
            .OfType<Deadlock>()
            .ToList();
        return new(await AddQueryHashesAsync(items, cancellationToken).ConfigureAwait(false), rows.Count - items.Count);
    }

    private async Task<IReadOnlyList<Deadlock>> AddQueryHashesAsync(List<Deadlock> items, CancellationToken cancellationToken)
    {
        // SQL Server allows about 2,000 parameters in one command.
        var handles = items.SelectMany(d => d.Processes).SelectMany(p => p.Frames).Select(f => f.SqlHandle)
            .Distinct().Take(1000).Select(Convert).ToArray();
        if (handles.Length == 0) return items;
        var found = await _adapter
            .QueryAsync<StatementHash>(SqlScripts.Load("Activity.StatementHashes"), new { Handles = handles }, cancellationToken)
            .ConfigureAwait(false);
        var hashes = found.ToLookup(h => (h.SqlHandle.ToLowerInvariant(), h.StartOffset), h => h.QueryHash);
        return items.Select(d => d with
        {
            Processes = d.Processes.Select(p => p with
            {
                QueryHashes = p.Frames.SelectMany(f => hashes[(f.SqlHandle, f.StartOffset)]).Distinct().ToArray()
            }).ToArray()
        }).ToList();

        static byte[] Convert(string hex) => System.Convert.FromHexString(hex.AsSpan(2));
    }

    private sealed record StatementHash(string SqlHandle, int StartOffset, string QueryHash);

    private sealed record DeadlockRow(DateTime OccurredUtc, string Report);
}
