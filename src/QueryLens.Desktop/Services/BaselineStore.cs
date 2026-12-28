using System.Text.Json;
using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;
using QueryLens.History;

namespace QueryLens.Desktop.Services;

/// <summary>Statement totals saved at one moment. ServerTime is on the server's clock.</summary>
public sealed record Baseline(DateTime ServerTime, DateTimeOffset SavedAt, IReadOnlyList<QueryCounter> Queries);

/// <summary>
/// One saved baseline per server, kept until it is replaced or cleared. SQL is always masked before it
/// reaches the file, whatever the setting shows. Without a path baselines live in memory only.
/// </summary>
public sealed class BaselineStore(string? path = null)
{
    private Dictionary<string, Baseline>? _all;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QueryLens", "baselines.json");

    public Baseline? Get(string server) => All().GetValueOrDefault(server);

    public void Save(string server, CounterReading reading)
    {
        var queries = reading.Masked ? reading.Queries
            : reading.Queries.Select(q => q with { SqlText = SqlTextMasker.Mask(q.SqlText) }).ToArray();
        var next = new Dictionary<string, Baseline>(All()) { [server] = new(reading.ServerTime, DateTimeOffset.UtcNow, queries) };
        Write(next);
    }

    public void Remove(string server)
    {
        var next = new Dictionary<string, Baseline>(All());
        if (next.Remove(server)) Write(next);
    }

    private Dictionary<string, Baseline> All()
    {
        if (_all is not null) return _all;
        if (path is null || !File.Exists(path)) return _all = [];
        try { return _all = JsonSerializer.Deserialize<Dictionary<string, Baseline>>(File.ReadAllText(path)) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return _all = []; }
    }

    private void Write(Dictionary<string, Baseline> next)
    {
        if (path is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            // Written beside and moved into place, so a failure leaves the old file whole.
            var temporary = path + ".tmp";
            File.Delete(temporary);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
                JsonSerializer.Serialize(stream, next);
            File.Move(temporary, path, overwrite: true);
        }
        _all = next;
    }
}
