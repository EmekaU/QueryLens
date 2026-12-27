using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;
using Xunit;

namespace QueryLens.Data.Tests;

public class BlockingChainTests
{
    private static BlockingSession Session(int id, int? blocker) =>
        new(id, blocker, null, null, null, null, id, null, null);

    private static string Show(BlockingNode node) => node.Blocked.Count == 0
        ? $"{node.Session.SessionId}"
        : $"{node.Session.SessionId}({string.Join(",", node.Blocked.Select(Show))})";

    private static string Build(params BlockingSession[] sessions) =>
        string.Join(" ", BlockingChain.Build(sessions).Select(Show));

    [Fact]
    public void Chain_starts_at_the_head_blocker() =>
        Assert.Equal("1(2(3))", Build(Session(3, 2), Session(2, 1), Session(1, null)));

    [Fact]
    public void Loop_shows_each_session_once() =>
        Assert.Equal("1(2)", Build(Session(1, 2), Session(2, 1)));

    [Fact]
    public void Session_waiting_on_a_loop_is_kept() =>
        Assert.Equal("2(3,1)", Build(Session(1, 2), Session(2, 3), Session(3, 2)));

    [Fact]
    public void Blocker_without_a_session_heads_its_chain() =>
        Assert.Equal("-2(5)", Build(Session(5, -2), Session(-2, null)));
}
