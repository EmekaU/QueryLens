using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;
using Xunit;

namespace QueryLens.Data.Tests;

public class SlowReasonTests
{
    [Theory]
    [InlineData("PAGELATCH_EX", -4, SlowReason.Latch)]
    [InlineData("ASYNC_IO_COMPLETION", -5, SlowReason.Disk)]
    [InlineData("SOMETHING_ELSE", -5, SlowReason.OtherWait)]
    [InlineData("SOMETHING_ELSE", -2, SlowReason.Lock)]
    [InlineData("SOMETHING_ELSE", -3, SlowReason.Lock)]
    [InlineData("SOMETHING_ELSE", 52, SlowReason.Lock)]
    [InlineData("PAGELATCH_EX", 52, SlowReason.Latch)]
    [InlineData("LCK_M_X", 52, SlowReason.Lock)]
    [InlineData("RESOURCE_SEMAPHORE", null, SlowReason.MemoryGrant)]
    public void Wait_type_is_read_before_the_blocker(string wait, int? blocker, SlowReason expected) =>
        Assert.Equal(expected, SlowReasons.For("suspended", wait, blocker));
}
