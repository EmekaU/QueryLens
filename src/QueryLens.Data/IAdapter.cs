namespace QueryLens.Data;

public interface IAdapter : IDisposable, IAsyncDisposable
{
    /// <summary>False before connecting, and after the server or driver has dropped the connection.</summary>
    bool IsOpen { get; }
    /// <summary>Opens the connection, or opens it again after it was dropped.</summary>
    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task ChangeDatabaseAsync(string databaseName, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<T>> QueryAsync<T>(
        string sql, object? parameters = null, CancellationToken cancellationToken = default);

    /// <summary>Returns the first column of the first row, or default when there is no row or the value is null.</summary>
    Task<T?> ExecuteScalarAsync<T>(
        string sql, object? parameters = null, CancellationToken cancellationToken = default);
}