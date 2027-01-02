using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QueryLens.Data;
using QueryLens.Data.Models;
using QueryLens.Data.SqlServer;
using QueryLens.Data.SqlServer.Queries;
using QueryLens.Desktop.ViewModels;
using QueryLens.History;
using QueryLens.Logging;

namespace QueryLens.Desktop.Services;

public static class DependencyInjection
{
    public static IServiceCollection AddQueryLens(this IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<ILogger>(_ => new QueryLensLogger(QueryLensLogger.DefaultDirectory, SqlErrorDetails.Describe));
        services.AddSingleton(_ => new SettingsStore(SettingsStore.DefaultPath));
        services.AddSingleton(_ => new HistoryStore(HistoryStore.DefaultPath));
        services.AddSingleton(_ => new ConnectionStore(ConnectionStore.DefaultFolder));
        services.AddSingleton(_ => new BaselineStore(BaselineStore.DefaultPath));
        services.AddScoped<ConnectionContext>();
        services.AddScoped<IAdapter>(sp => new SqlServerAdapter(
            sp.GetRequiredService<ConnectionContext>().Info ?? throw new InvalidOperationException("Connection was not configured."),
            sp.GetRequiredService<ILogger>()));
        services.AddScoped<ServerQueries>();
        services.AddScoped<StorageQueries>();
        services.AddScoped<IndexQueries>();
        services.AddScoped<TraceQueries>();
        services.AddScoped(sp => new ActivityQueries(sp.GetRequiredService<IAdapter>(), maskSqlText: true));
        services.AddScoped(sp => new PerformanceQueries(sp.GetRequiredService<IAdapter>(), maskSqlText: true));
        services.AddScoped<IDiagnosticsSession, SqlServerDiagnosticsSession>();
        services.AddSingleton<IDiagnosticsSessionFactory, DiagnosticsSessionFactory>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();
        return services;
    }
}

internal sealed class ConnectionContext
{
    public DbConnectionInfo? Info { get; set; }
}

internal sealed class DiagnosticsSessionFactory(IServiceScopeFactory scopes) : IDiagnosticsSessionFactory
{
    public async Task<DiagnosticsConnection> OpenAsync(DbConnectionInfo info, CancellationToken token)
    {
        var scope = scopes.CreateAsyncScope();
        try
        {
            var context = scope.ServiceProvider.GetRequiredService<ConnectionContext>();
            context.Info = info;
            var adapter = scope.ServiceProvider.GetRequiredService<IAdapter>();
            context.Info = null; // Don't keep an additional credential object in the scope.
            await adapter.ConnectAsync(token).ConfigureAwait(false);
            return new DiagnosticsConnection(scope.ServiceProvider.GetRequiredService<IDiagnosticsSession>(), scope.DisposeAsync);
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }
}
