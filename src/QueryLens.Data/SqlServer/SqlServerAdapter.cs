using System.Data;
using System.Diagnostics.CodeAnalysis;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Data.Models;

namespace QueryLens.Data.SqlServer;

/// <summary>
/// Owns one SQL Server connection until disposed. Await each operation before
/// starting another; do not share this adapter across concurrent operations.
/// </summary>
[SuppressMessage("ReSharper", "ConvertIfStatementToSwitchStatement")]
public sealed class SqlServerAdapter : IAdapter
{
    private const int CommandTimeoutSeconds = 30;

    private readonly SqlConnection _connection;
    private readonly ILogger _logger;
    private bool _disposed;

    public SqlServerAdapter(DbConnectionInfo connectionInfo, ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
        ArgumentNullException.ThrowIfNull(connectionInfo);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionInfo.Host);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionInfo.DatabaseName);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionInfo.Username);
        ArgumentException.ThrowIfNullOrEmpty(connectionInfo.Password);
        if (connectionInfo.Port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(connectionInfo), "Port must be between 1 and 65535.");

        _connection = new SqlConnection(BuildConnectionString(connectionInfo));
    }

    private static string BuildConnectionString(DbConnectionInfo connectionInfo)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = $"{connectionInfo.Host},{connectionInfo.Port}",
            InitialCatalog = connectionInfo.DatabaseName,
            UserID = connectionInfo.Username,
            Password = connectionInfo.Password,
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = connectionInfo.TrustServerCertificate,
            PersistSecurityInfo = false,
            ApplicationName = "QueryLens",
            ConnectTimeout = 10
        };

        return builder.ConnectionString;
    }

    public bool IsOpen => !_disposed && _connection.State == ConnectionState.Open;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (_connection.State == ConnectionState.Open)
            return;

        if (_connection.State == ConnectionState.Broken)
            await _connection.CloseAsync().ConfigureAwait(false);

        await LogFailureAsync("Connect", async () =>
        {
            await _connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connected to SQL Server");
    }

    public async Task ChangeDatabaseAsync(string databaseName, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        cancellationToken.ThrowIfCancellationRequested();

        if (_connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Connect before changing databases.");

        await LogFailureAsync("Change database", async () =>
        {
            await _connection.ChangeDatabaseAsync(databaseName, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<T>> QueryAsync<T>(
        string sql, object? parameters = null, CancellationToken cancellationToken = default)
    {
        var command = CreateCommand(sql, parameters, cancellationToken);
        var rows = await LogFailureAsync(
            $"Query {SqlScripts.NameOf(sql)}", () => _connection.QueryAsync<T>(command), cancellationToken)
            .ConfigureAwait(false);
        return rows.AsList();
    }

    public async Task<T?> ExecuteScalarAsync<T>(
        string sql, object? parameters = null, CancellationToken cancellationToken = default)
    {
        var command = CreateCommand(sql, parameters, cancellationToken);
        return await LogFailureAsync(
            $"Query {SqlScripts.NameOf(sql)}", () => _connection.ExecuteScalarAsync<T>(command), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<T> LogFailureAsync<T>(
        string operation, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        // A cancelled request is expected, whatever exception the driver raises for it.
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(e, "{Operation} failed", operation);
            throw;
        }
    }

    private CommandDefinition CreateCommand(string sql, object? parameters, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        cancellationToken.ThrowIfCancellationRequested();

        if (_connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Connect before running queries.");

        return new CommandDefinition(
            sql, parameters, commandTimeout: CommandTimeoutSeconds, cancellationToken: cancellationToken);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connection.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _connection.DisposeAsync().ConfigureAwait(false);
    }
}
