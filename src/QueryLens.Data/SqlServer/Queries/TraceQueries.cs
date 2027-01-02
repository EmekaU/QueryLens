using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;

namespace QueryLens.Data.SqlServer.Queries;

/// <summary>
/// A short Extended Events trace of the current database. This is the one thing QueryLens creates on a
/// server: an event session held in memory, which <see cref="StopAsync"/> removes.
/// </summary>
public sealed class TraceQueries(IAdapter adapter)
{
    // One for each computer, so two people tracing the same server don't stop each other.
    private static readonly string Name = "QueryLens_NPlusOne_"
        + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName)))[..8];

    public Task<bool> CanTraceAsync(CancellationToken token = default) =>
        adapter.ExecuteScalarAsync<bool>(SqlScripts.Load("Trace.CanTrace"), cancellationToken: token);

    public async Task StartAsync(CancellationToken token = default) =>
        await adapter.ExecuteScalarAsync<int?>(SqlScripts.Load("Trace.StartTrace"), new { Name }, token).ConfigureAwait(false);

    public async Task StopAsync(CancellationToken token = default) =>
        await adapter.ExecuteScalarAsync<int?>(SqlScripts.Load("Trace.StopTrace"), new { Name }, token).ConfigureAwait(false);

    /// <summary>The calls held now, including ones returned before. Null when the trace is no longer running.</summary>
    public async Task<TraceBatch?> ReadAsync(bool mask, CancellationToken token = default)
    {
        var xml = await adapter.ExecuteScalarAsync<string>(SqlScripts.Load("Trace.ReadTrace"), new { Name }, token)
            .ConfigureAwait(false);
        return xml is null ? null : Parse(xml, mask);
    }

    private static TraceBatch Parse(string xml, bool mask)
    {
        var root = XElement.Parse(xml);
        var calls = new List<TracedCall>();
        var events = root.Elements("event").ToArray();
        foreach (var e in events)
        {
            string? Value(string kind, string name) =>
                e.Elements(kind).FirstOrDefault(x => (string?)x.Attribute("name") == name)?.Element("value")?.Value;
            var text = Value("data", (string?)e.Attribute("name") == "rpc_completed" ? "statement" : "batch_text");
            if (string.IsNullOrWhiteSpace(text)) continue;
            var call = NPlusOneDetector.Read(
                int.Parse(Value("action", "session_id") ?? "0", CultureInfo.InvariantCulture),
                long.Parse(Value("action", "event_sequence") ?? "0", CultureInfo.InvariantCulture),
                (DateTime)e.Attribute("timestamp")!,
                long.Parse(Value("data", "row_count") ?? "0", CultureInfo.InvariantCulture), text, mask);
            if (call is not null) calls.Add(call);
        }
        return new(calls, events.Length, (long?)root.Attribute("totalEventsProcessed") ?? events.Length);
    }
}
