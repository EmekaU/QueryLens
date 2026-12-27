namespace QueryLens.Data.Models;

public sealed class DbConnectionInfo
{
    public required string Host { get; init; }
    public int Port { get; init; } = 1433;
    public required string DatabaseName { get; init; }
    public required string Username { get; init; }
    public required string Password { get; init; }
    public bool TrustServerCertificate { get; init; }
}
