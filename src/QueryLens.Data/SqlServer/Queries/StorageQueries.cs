using QueryLens.Data.Models;

namespace QueryLens.Data.SqlServer.Queries;

/// <summary>
/// Storage queries. The caller owns the adapter and must connect it first.
/// </summary>
public sealed class StorageQueries
{
    private readonly IAdapter _adapter;

    public StorageQueries(IAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        _adapter = adapter;
    }

    /// <summary>Data and log size of each database on the server.</summary>
    public Task<IReadOnlyList<DatabaseSize>> GetDatabaseSizesAsync(CancellationToken cancellationToken = default) =>
        _adapter.QueryAsync<DatabaseSize>(
            SqlScripts.Load("Storage.DatabaseSizes"), cancellationToken: cancellationToken);

    /// <summary>Disk space on the server. Requires permission to view server state.</summary>
    public Task<IReadOnlyList<VolumeSpace>> GetVolumesAsync(CancellationToken cancellationToken = default) =>
        _adapter.QueryAsync<VolumeSpace>(
            SqlScripts.Load("Storage.Volumes"), cancellationToken: cancellationToken);

    /// <summary>Files of the current database, with the space used inside each.</summary>
    public Task<IReadOnlyList<DatabaseFile>> GetCurrentDatabaseFilesAsync(
        CancellationToken cancellationToken = default) =>
        _adapter.QueryAsync<DatabaseFile>(
            SqlScripts.Load("Storage.DatabaseFiles"), cancellationToken: cancellationToken);

    /// <summary>
    /// Table sizes in the current database, largest first.
    /// Requires permission to view database state and definitions.
    /// </summary>
    public Task<IReadOnlyList<TableSize>> GetCurrentDatabaseTableSizesAsync(
        CancellationToken cancellationToken = default, int top = 500)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        return _adapter.QueryAsync<TableSize>(
            SqlScripts.Load("Storage.TableSizes"), new { Top = top }, cancellationToken);
    }
}
