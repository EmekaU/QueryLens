using QueryLens.Data.Models;

namespace QueryLens.Data.SqlServer.Queries;

/// <summary>
/// Server-wide queries. The caller owns the adapter and must connect it first.
/// </summary>
public sealed class ServerQueries
{
    private readonly IAdapter _adapter;

    public ServerQueries(IAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        _adapter = adapter;
    }

    public bool IsConnected => _adapter.IsOpen;

    public Task ReconnectAsync(CancellationToken cancellationToken = default) => _adapter.ConnectAsync(cancellationToken);

    public async Task<ServerInfo> GetServerInfoAsync(CancellationToken cancellationToken = default)
    {
        var rows = await _adapter
            .QueryAsync<ServerInfo>(SqlScripts.Load("Server.ServerInfo"), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return rows.Single();
    }

    /// <summary>Time since SQL Server started. Requires permission to view server state.</summary>
    public async Task<TimeSpan> GetUptimeAsync(CancellationToken cancellationToken = default)
    {
        var seconds = await _adapter
            .ExecuteScalarAsync<long>(SqlScripts.Load("Server.Uptime"), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Databases visible to the login, which may not be all of them.</summary>
    public Task<IReadOnlyList<DatabaseSummary>> GetDatabasesAsync(CancellationToken cancellationToken = default) =>
        _adapter.QueryAsync<DatabaseSummary>(SqlScripts.Load("Server.Databases"), cancellationToken: cancellationToken);
}
