using Xunit;

namespace QueryLens.Data.Tests;

/// <summary>
/// Runs only when QUERYLENS_TEST_PASSWORD is set. Use a throwaway local server: the tests create load and locks.
/// </summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("QUERYLENS_TEST_PASSWORD")))
            Skip = "Set QUERYLENS_TEST_PASSWORD (and optionally QUERYLENS_TEST_PORT) to run.";
    }
}
