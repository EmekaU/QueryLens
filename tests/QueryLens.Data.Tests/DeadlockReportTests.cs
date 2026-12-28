using QueryLens.Data.Diagnostics;
using Xunit;

namespace QueryLens.Data.Tests;

public sealed class DeadlockReportTests
{
    private const string Report = """
        <event name="xml_deadlock_report"><data name="xml_report"><value><deadlock>
          <victim-list><victimProcess id="p1"/></victim-list>
          <process-list>
            <process id="p1" spid="57" clientapp="Shop" loginname="app" currentdbname="Store" lockMode="X" waittime="2682" isolationlevel="read committed (2)">
              <stackFrames><frame id="00" module="sqlpal"/></stackFrames>
              <executionStack><frame procname="adhoc">unknown</frame><frame procname="adhoc">
                UPDATE dbo.Orders SET Note = 'secret-note' WHERE OrderId = 4242</frame></executionStack>
              <inputbuf>EXEC dbo.Ship @customer = 'secret-name'</inputbuf>
            </process>
            <process id="p2" spid="60"><executionStack><frame>SELECT 1</frame></executionStack><inputbuf>SELECT 'cut off</inputbuf></process>
          </process-list>
          <resource-list>
            <keylock objectname="Store.dbo.Orders" indexname="PK_Orders">
              <owner-list><owner id="p2" mode="X"/></owner-list>
              <waiter-list><waiter id="p1" mode="U"/></waiter-list>
            </keylock>
          </resource-list>
        </deadlock></value></data></event>
        """;

    [Fact]
    public void Reads_both_sides_and_masks_every_piece_of_sql()
    {
        var deadlock = DeadlockReport.Parse(DateTime.UtcNow, Report, SqlTextMasker.Mask)!;

        var victim = deadlock.Processes[0];
        Assert.True(victim.IsVictim);
        Assert.Equal((57, "Store", "Shop", 2682L), (victim.SessionId, victim.DatabaseName, victim.Application, victim.WaitMilliseconds));
        Assert.Equal("UPDATE dbo.Orders SET Note = ? WHERE OrderId = ?", victim.Statement);
        Assert.Equal("EXEC dbo.Ship @customer = ?", victim.SentText);
        // Text cut off part way can't be read safely, so none of it is shown.
        Assert.Equal(SqlTextMasker.Hidden, deadlock.Processes[1].SentText);
        var resource = Assert.Single(deadlock.Resources);
        Assert.Equal("Store.dbo.Orders", resource.ObjectName);
        Assert.Equal(60, Assert.Single(resource.Holders).SessionId);
        Assert.Equal(57, Assert.Single(resource.Waiters).SessionId);
    }

    [Theory]
    [InlineData("not xml")]
    [InlineData("<event/>")]
    [InlineData("<deadlock/>")]
    public void An_unreadable_report_is_left_out(string report) =>
        Assert.Null(DeadlockReport.Parse(DateTime.UtcNow, report, SqlTextMasker.Mask));
}
