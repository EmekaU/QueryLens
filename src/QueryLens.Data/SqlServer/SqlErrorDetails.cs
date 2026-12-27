using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace QueryLens.Data.SqlServer;

/// <summary>The parts of a SQL Server error that are safe to log. The message is not one of them.</summary>
public static class SqlErrorDetails
{
    public static string? Describe(DbException exception) => exception is SqlException sql
        ? $"Number={sql.Number} State={sql.State} Class={sql.Class} Line={sql.LineNumber}"
        : null;
}
