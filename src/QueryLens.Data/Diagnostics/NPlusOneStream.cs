using QueryLens.Data.Models;

namespace QueryLens.Data.Diagnostics;

/// <summary>
/// Finds N+1 in the order of calls each connection made, as they arrive. A call is kept only until
/// what followed it is known, then dropped.
/// </summary>
public sealed class NPlusOneStream
{
    public const int MinimumRuns = 5;
    // A longer silence means the connection moved on to other work.
    private static readonly TimeSpan MaximumGap = TimeSpan.FromSeconds(5);
    // A silent connection is only judged finished after the gap, and the server's delay in handing over events.
    private static readonly TimeSpan SilentFor = MaximumGap + TimeSpan.FromSeconds(3);
    private const int CallsExamined = 2000;

    private sealed class Connection
    {
        public readonly List<TracedCall> Calls = [];
        public readonly HashSet<long> Reported = [];
        public DateTimeOffset Heard;
    }

    private readonly Dictionary<int, Connection> _connections = [];

    public int Held => _connections.Values.Sum(c => c.Calls.Count);

    /// <summary>Takes calls not seen before, and returns the cases that are now complete.</summary>
    public IReadOnlyList<NPlusOneMatch> Add(IEnumerable<TracedCall> calls, DateTimeOffset now)
    {
        foreach (var group in calls.GroupBy(c => c.SessionId))
        {
            if (!_connections.TryGetValue(group.Key, out var connection)) _connections[group.Key] = connection = new();
            connection.Calls.AddRange(group);
            connection.Calls.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
            connection.Heard = now;
        }
        var found = new List<NPlusOneMatch>();
        foreach (var (id, connection) in _connections.ToArray())
        {
            Check(connection, now - connection.Heard >= SilentFor, found);
            if (connection.Calls.Count == 0) _connections.Remove(id);
        }
        return found;
    }

    /// <summary>Returns what is left, when no more calls will come.</summary>
    public IReadOnlyList<NPlusOneMatch> Finish()
    {
        var found = new List<NPlusOneMatch>();
        foreach (var connection in _connections.Values) Check(connection, true, found);
        _connections.Clear();
        return found;
    }

    private static void Check(Connection connection, bool silent, List<NPlusOneMatch> found)
    {
        var calls = connection.Calls;
        var claimed = new HashSet<int>();
        // The earliest list whose lookups may still be arriving; everything before it is done with.
        var open = calls.Count;
        // Latest first, so a lookup belongs to the nearest list before it.
        for (var parent = calls.Count - 1; parent >= 0; parent--)
        {
            var first = calls[parent];
            if (first.Rows < MinimumRuns) continue;
            var children = new Dictionary<string, List<int>>();
            var last = first.At;
            var ended = silent;
            for (var i = parent + 1; i < calls.Count; i++)
            {
                var call = calls[i];
                if (call.Shape == first.Shape || call.At - last > MaximumGap || i > parent + CallsExamined)
                {
                    ended = true;
                    break;
                }
                last = call.At;
                if (claimed.Contains(i)) continue;
                if (!children.TryGetValue(call.Shape, out var runs)) children[call.Shape] = runs = [];
                runs.Add(i);
            }
            if (!ended) open = parent;
            var report = ended && !connection.Reported.Contains(first.Sequence);
            foreach (var (shape, runs) in children)
            {
                // About once for each row. Fewer is usual when some rows share a value or are skipped.
                if (runs.Count < MinimumRuns || runs.Count > first.Rows + first.Rows / 5 || runs.Count * 2 < first.Rows) continue;
                claimed.UnionWith(runs);
                if (report) found.Add(new(first.At, first.Shape, first.Sql, shape, calls[runs[0]].Sql, first.Rows, runs.Count));
            }
            if (ended) connection.Reported.Add(first.Sequence);
        }
        calls.RemoveRange(0, open);
        if (calls.Count == 0) connection.Reported.Clear();
        else connection.Reported.RemoveWhere(s => s < calls[0].Sequence);
    }
}
