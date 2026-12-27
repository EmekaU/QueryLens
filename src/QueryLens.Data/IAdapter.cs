namespace QueryLens.Data;

public interface IAdapter : IDisposable, IAsyncDisposable
{
    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task ChangeDatabaseAsync(string databaseName, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<T>> QueryAsync<T>(
        string sql, object? parameters = null, CancellationToken cancellationToken = default);

    /// <summary>Returns the first column of the first row, or default when there is no row or the value is null.</summary>
    Task<T?> ExecuteScalarAsync<T>(
        string sql, object? parameters = null, CancellationToken cancellationToken = default);
}