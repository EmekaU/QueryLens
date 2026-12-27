using QueryLens.Data.Models;
using QueryLens.Desktop.Services;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class WaitDeltaTests
{
    private static LiveSnapshot Sample(DateTimeOffset at, params WaitStat[] waits) => new(at, 1, [], [], waits, false);

    [Fact]
    public void Uses_interval_deltas_and_excludes_known_idle_waits()
    {
        var now = DateTimeOffset.UtcNow;
        var previous = Sample(now, new WaitStat("PAGEIOLATCH_SH", 2, 100, 50, 0, false));
        var current = Sample(now.AddSeconds(5), new WaitStat("PAGEIOLATCH_SH", 3, 130, 50, 0, false),
            new WaitStat("LAZYWRITER_SLEEP", 10, 9000, 2000, 0, true));
        var delta = WaitDelta.Between(previous, current);
        Assert.Equal(5, delta.Seconds);
        var wait = Assert.Single(delta.Waits);
        Assert.Equal(30, wait.Milliseconds);
        Assert.Equal(1, wait.Tasks);
    }

    [Fact]
    public void Counter_reset_discards_negative_deltas()
    {
        var now = DateTimeOffset.UtcNow;
        var previous = Sample(now, new WaitStat("WRITELOG", 30, 1000, 50, 0, false));
        var current = Sample(now.AddSeconds(5), new WaitStat("WRITELOG", 1, 10, 10, 0, false));
        var delta = WaitDelta.Between(previous, current);
        Assert.True(delta.Reset);
        Assert.Empty(delta.Waits);
    }
}
