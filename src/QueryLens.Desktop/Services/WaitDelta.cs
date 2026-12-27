using QueryLens.Data.Models;

namespace QueryLens.Desktop.Services;

public sealed record WaitDifference(string Name, long Milliseconds, long Tasks);
public sealed record WaitWindow(double Seconds, bool Reset, IReadOnlyList<WaitDifference> Waits);

public static class WaitDelta
{
    public static WaitWindow Between(LiveSnapshot previous, LiveSnapshot current)
    {
        var seconds = (current.CapturedAt - previous.CapturedAt).TotalSeconds;
        if (seconds <= 0) return new(0, false, []);
        var before = previous.Waits.ToDictionary(w => w.WaitType);
        if (current.Waits.Any(w => before.TryGetValue(w.WaitType, out var b) &&
            (w.WaitMilliseconds < b.WaitMilliseconds || w.WaitCount < b.WaitCount)))
            return new(seconds, true, []);
        var changes = current.Waits.Where(w => !w.IsBackground).Select(w =>
        {
            before.TryGetValue(w.WaitType, out var old);
            return new WaitDifference(w.WaitType, w.WaitMilliseconds - (old?.WaitMilliseconds ?? 0),
                w.WaitCount - (old?.WaitCount ?? 0));
        }).Where(w => w.Milliseconds > 0).OrderByDescending(w => w.Milliseconds).Take(6).ToArray();
        return new(seconds, false, changes);
    }
}
