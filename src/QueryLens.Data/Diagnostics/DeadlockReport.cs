using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using QueryLens.Data.Models;

namespace QueryLens.Data.Diagnostics;

/// <summary>
/// Reads SQL Server's deadlock XML. Only the named fields are kept, and every piece of SQL text
/// goes through the given function, so the raw report never leaves this class.
/// </summary>
public static class DeadlockReport
{
    /// <returns>Null when the report is not a deadlock that can be read.</returns>
    public static Deadlock? Parse(DateTime occurredUtc, string report, Func<string?, string?> sql)
    {
        XElement? deadlock;
        try { deadlock = XDocument.Parse(report).Descendants("deadlock").FirstOrDefault(); }
        // The parser's message can quote the report, so it is not kept.
        catch (XmlException) { return null; }
        if (deadlock is null) return null;

        var victims = deadlock.Descendants("victimProcess").Select(v => (string?)v.Attribute("id")).ToHashSet();
        var sessions = new Dictionary<string, int>();
        var processes = new List<DeadlockProcess>();
        foreach (var p in deadlock.Elements("process-list").Elements("process"))
        {
            var id = (string?)p.Attribute("id") ?? "";
            var session = (int)(Number(p, "spid") ?? 0);
            sessions[id] = session;
            string? Text(string? value) => string.IsNullOrWhiteSpace(value) || value.Trim() == "unknown" ? null : sql(value.Trim());
            var statement = p.Elements("executionStack").Elements("frame")
                .Select(f => Text(f.Value)).FirstOrDefault(t => t is not null);
            var frames = p.Elements("executionStack").Elements("frame")
                .Select(f => (Handle: (string?)f.Attribute("sqlhandle"), Start: Number(f, "stmtstart") ?? 0))
                .Where(f => IsHandle(f.Handle))
                .Select(f => new DeadlockFrame(f.Handle!.ToLowerInvariant(), (int)f.Start)).ToArray();
            processes.Add(new(session, victims.Contains(id), (string?)p.Attribute("currentdbname"),
                (string?)p.Attribute("clientapp"), (string?)p.Attribute("loginname"), (string?)p.Attribute("lockMode"),
                Number(p, "waittime"), (string?)p.Attribute("isolationlevel"), statement, Text(p.Element("inputbuf")?.Value)) { Frames = frames });
        }
        if (processes.Count == 0) return null;

        IReadOnlyList<DeadlockLock> Locks(XElement resource, string list, string item) =>
            resource.Elements(list).Elements(item)
                .Select(l => new DeadlockLock(sessions.GetValueOrDefault((string?)l.Attribute("id") ?? ""), (string?)l.Attribute("mode")))
                .ToArray();
        var resources = deadlock.Elements("resource-list").Elements()
            .Select(r => new DeadlockResource(r.Name.LocalName, (string?)r.Attribute("objectname"), (string?)r.Attribute("indexname"),
                Locks(r, "owner-list", "owner"), Locks(r, "waiter-list", "waiter")))
            .ToArray();
        return new(occurredUtc, processes, resources);
    }

    // A handle of zeros stands for no statement at all.
    private static bool IsHandle(string? value) => value is { Length: > 2 and <= 130 } && value.Length % 2 == 0
        && value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && value.Skip(2).All(char.IsAsciiHexDigit)
        && value.Skip(2).Any(c => c != '0');

    private static long? Number(XElement element, string name) =>
        long.TryParse((string?)element.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}
