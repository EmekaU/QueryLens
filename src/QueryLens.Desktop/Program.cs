using Avalonia;
using Microsoft.Extensions.Logging;
using QueryLens.Data.SqlServer;
using QueryLens.Logging;

namespace QueryLens.Desktop;

internal static class Program
{
    /// <summary>The app's log. Pass it to adapters so their failures are recorded.</summary>
    public static ILogger Log { get; } = 
        new QueryLensLogger(QueryLensLogger.DefaultDirectory, SqlErrorDetails.Describe);

    [STAThread]
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.LogCritical(e.ExceptionObject as Exception, "Unhandled exception");
        TaskScheduler.UnobservedTaskException += (_, e) =>
            Log.LogError(e.Exception, "Unobserved task exception");

        Log.LogInformation("QueryLens started");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        Log.LogInformation("QueryLens closed");
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
