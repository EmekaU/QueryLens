using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using QueryLens.Data.Models;
using QueryLens.Desktop.Services;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class LocalSqlFactAttribute : FactAttribute
{
    public LocalSqlFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = 0)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("QUERYLENS_TEST_PASSWORD")))
            Skip = "Set QUERYLENS_TEST_PASSWORD for the disposable local SQL Server lab.";
    }
}

public sealed class ConnectionIntegrationTests
{
    [LocalSqlFact]
    public async Task DI_connection_collects_all_dashboard_sections_and_reconnects()
    {
        await using var provider = new ServiceCollection().AddQueryLens().BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var factory = provider.GetRequiredService<IDiagnosticsSessionFactory>();
        var info = new DbConnectionInfo
        {
            Host = "localhost", Port = int.Parse(Environment.GetEnvironmentVariable("QUERYLENS_TEST_PORT") ?? "1433"),
            DatabaseName = "PerformanceLab", Username = "sa",
            Password = Environment.GetEnvironmentVariable("QUERYLENS_TEST_PASSWORD")!, TrustServerCertificate = true
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        for (var i = 0; i < 2; i++)
        {
            await using var connection = await factory.OpenAsync(info, timeout.Token);
            var overview = await connection.Session.InspectAsync(timeout.Token);
            Assert.True(overview.CanMonitor);
            await connection.Session.GetLiveAsync(false, timeout.Token);
            await connection.Session.GetWorkloadAsync(false, timeout.Token);
            var storage = await connection.Session.GetStorageAsync(false, timeout.Token);
            Assert.Contains(storage.Tables, t => t.TableName == "Orders");
            await connection.Session.GetCountersAsync(null, timeout.Token);
            await connection.Session.GetIndexesAsync(timeout.Token);
            if (overview.QueryStoreState is "READ_WRITE" or "READ_ONLY")
                await connection.Session.GetHistoryAsync(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now, timeout.Token);
        }
    }
}
