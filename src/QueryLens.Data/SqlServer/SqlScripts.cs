using System.Collections.Concurrent;

namespace QueryLens.Data.SqlServer;

/// <summary>
/// Loads the .sql files under SqlServer/Sql, which are embedded in this assembly.
/// </summary>
internal static class SqlScripts
{
    private const string Prefix = "QueryLens.Data.SqlServer.Sql.";

    private static readonly ConcurrentDictionary<string, string> Cache = new();

    public static string Load(string name) => Cache.GetOrAdd(name, Read);

    /// <summary>The name of a loaded script, for logs. SQL that did not come from a file has none.</summary>
    public static string NameOf(string sql) =>
        Cache.FirstOrDefault(entry => ReferenceEquals(entry.Value, sql)).Key ?? "(unnamed)";

    private static string Read(string name)
    {
        var resourceName = $"{Prefix}{name}.sql";
        using var stream = typeof(SqlScripts).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded SQL script '{resourceName}' was not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
