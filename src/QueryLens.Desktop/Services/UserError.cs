using Microsoft.Data.SqlClient;

namespace QueryLens.Desktop.Services;

public static class UserError
{
    // Do not show raw driver messages: they can echo SQL text, login names or values.
    public static string Describe(Exception error) => error switch
    {
        SqlException { Number: 18456 } => "SQL Server rejected the login. Check the SQL username and password.",
        SqlException { Number: 4060 or 916 } => "The selected database is unavailable to this login. Check the database name and access.",
        SqlException { Number: 229 or 297 or 300 or 262 } or UnauthorizedAccessException =>
            "This collector needs additional monitoring permissions. Ask your DBA to review access; no server settings were changed.",
        SqlException { Number: -2 } => "SQL Server did not finish before the timeout. Monitoring is paused; check connectivity and server load before retrying.",
        SqlException { Number: 207 or 208 } => "This SQL Server version does not expose a required diagnostic field or view.",
        SqlException sql => $"SQL connection or collection failed (SQL error {sql.Number}). Check server/port, network access and certificate trust. Details without SQL values are in the local log.",
        OperationCanceledException => "Operation cancelled.",
        _ => "The operation could not finish. Monitoring is paused. Check the local log before retrying."
    };
}
