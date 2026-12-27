using System.Data.Common;
using Microsoft.Extensions.Logging;

namespace QueryLens.Logging;

/// <summary>
/// Writes one file per day and keeps a week of them. Exceptions go through <see cref="SafeExceptionText"/>.
/// Never pass SQL text, parameters or result values in a log message.
/// </summary>
public sealed class QueryLensLogger : ILogger
{
    private const int DaysKept = 7;

    private readonly string _directory;
    private readonly Lock _gate = new();
    private readonly Func<DbException, string?>? _databaseDetails;

    public QueryLensLogger(string directory, Func<DbException, string?>? databaseDetails = null)
    {
        _databaseDetails = databaseDetails;
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
        DeleteOldFiles();
    }

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QueryLens", "logs");

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel is >= LogLevel.Information and not LogLevel.None;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;

        var now = DateTime.UtcNow;
        var entry = $"{now:O} [{logLevel}] {formatter(state, null)}{Environment.NewLine}";
        if (exception is not null)
            entry += SafeExceptionText.Describe(exception, _databaseDetails);

        // A log that cannot be written must not take the app down.
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(_directory);
                File.AppendAllText(Path.Combine(_directory, $"querylens-{now:yyyyMMdd}.log"), entry);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void DeleteOldFiles()
    {
        try
        {
            if (!Directory.Exists(_directory))
                return;

            foreach (var file in Directory.EnumerateFiles(_directory, "querylens-*.log"))
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-DaysKept))
                    File.Delete(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
