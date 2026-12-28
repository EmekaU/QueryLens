using System.Text.Json;
using System.Text.Json.Serialization;

namespace QueryLens.Desktop.Services;

public sealed record AppSettings
{
    public static readonly int[] BlockedChoices = [1, 5, 15, 30, 60];
    public static readonly int[] TransactionChoices = [1, 5, 15, 60];
    public static readonly int[] RunningChoices = [10, 30, 60, 300];
    public static readonly int[] ChattyRateChoices = [60, 300, 600, 1200, 6000];
    public static readonly int[] ChattySpeedChoices = [1, 5, 10, 50];
    public static readonly int[] NPlusOneRunChoices = [5, 10, 20, 50, 100];
    public static readonly int[] NPlusOneReadingChoices = [1, 2, 3, 5];
    public static readonly int[] RefreshChoices = [2, 5, 10, 30, 60];
    public static readonly int[] ActivityRowChoices = [100, 250, 500, 1000];
    public static readonly int[] TopQueryChoices = [10, 20, 50, 100];
    public static readonly int[] TableChoices = [50, 100, 200, 500, 1000];
    public static readonly int[] HistoryChoices = [10, 20, 50, 100];
    public static readonly int[] IndexChoices = [10, 20, 50, 100];

    /// <summary>Never saved: every start of the app begins with masking on.</summary>
    [JsonIgnore] public bool MaskSql { get; init; } = true;
    public bool RecordHistory { get; init; } = true;
    public int BlockedSeconds { get; init; } = 5;
    public int TransactionMinutes { get; init; } = 1;
    public int RunningSeconds { get; init; } = 30;
    public int RefreshSeconds { get; init; } = 5;
    public int ChattyPerMinute { get; init; } = 600;
    public int ChattyMilliseconds { get; init; } = 10;
    public int NPlusOneRuns { get; init; } = 10;
    public int NPlusOneReadings { get; init; } = 2;
    public int ActivityRows { get; init; } = 500;
    public int TopQueries { get; init; } = 20;
    public int Tables { get; init; } = 200;
    public int HistoryQueries { get; init; } = 20;
    public int IndexRows { get; init; } = 20;

    /// <summary>A hand-edited file can't ask the server for more than the choices allow.</summary>
    public AppSettings Sanitized()
    {
        var d = new AppSettings();
        static int Pick(int value, int[] choices, int fallback) => choices.Contains(value) ? value : fallback;
        return this with
        {
            BlockedSeconds = Pick(BlockedSeconds, BlockedChoices, d.BlockedSeconds),
            TransactionMinutes = Pick(TransactionMinutes, TransactionChoices, d.TransactionMinutes),
            RunningSeconds = Pick(RunningSeconds, RunningChoices, d.RunningSeconds),
            ChattyPerMinute = Pick(ChattyPerMinute, ChattyRateChoices, d.ChattyPerMinute),
            ChattyMilliseconds = Pick(ChattyMilliseconds, ChattySpeedChoices, d.ChattyMilliseconds),
            NPlusOneRuns = Pick(NPlusOneRuns, NPlusOneRunChoices, d.NPlusOneRuns),
            NPlusOneReadings = Pick(NPlusOneReadings, NPlusOneReadingChoices, d.NPlusOneReadings),
            RefreshSeconds = Pick(RefreshSeconds, RefreshChoices, d.RefreshSeconds),
            ActivityRows = Pick(ActivityRows, ActivityRowChoices, d.ActivityRows),
            TopQueries = Pick(TopQueries, TopQueryChoices, d.TopQueries),
            Tables = Pick(Tables, TableChoices, d.Tables),
            HistoryQueries = Pick(HistoryQueries, HistoryChoices, d.HistoryQueries),
            IndexRows = Pick(IndexRows, IndexChoices, d.IndexRows)
        };
    }
}

/// <summary>Holds the current settings. Without a path they live in memory only.</summary>
public sealed class SettingsStore
{
    private readonly string? _path;
    private volatile AppSettings _current = new();

    public SettingsStore(string? path = null)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try { _current = (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new()).Sanitized(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QueryLens", "settings.json");

    public AppSettings Current => _current;

    /// <returns>False when the change applies but could not be saved.</returns>
    public bool Update(AppSettings settings)
    {
        _current = settings.Sanitized();
        if (_path is null) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_current));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
