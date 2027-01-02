using Microsoft.Data.SqlClient;
using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;
using QueryLens.Data.SqlServer;
using QueryLens.Data.SqlServer.Queries;
using Xunit;

namespace QueryLens.Data.Tests;

public class NPlusOneTraceTests
{
    private static long _sequence;

    private static TracedCall Call(string sql, long rows, int session = 60, double seconds = 0) =>
        NPlusOneDetector.Read(session, ++_sequence, new DateTime(2027, 1, 1).AddSeconds(seconds), rows, sql, mask: true)!;

    private static IEnumerable<TracedCall> Lookups(int count, int session = 60) =>
        Enumerable.Range(1, count).Select(i => Call($"exec sp_executesql N'SELECT * FROM Items WHERE OrderId = @id',N'@id int',@id={i}", 1, session)).ToArray();

    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static IReadOnlyList<NPlusOneMatch> Find(IEnumerable<TracedCall> calls)
    {
        var stream = new NPlusOneStream();
        return [.. stream.Add(calls, Now), .. stream.Finish()];
    }

    [Fact]
    public void A_list_followed_by_a_lookup_for_each_row_is_found()
    {
        var found = Assert.Single(Find([Call("SELECT * FROM Orders", 20), .. Lookups(20)]));
        Assert.Equal((20L, 20), (found.Rows, found.Runs));
        Assert.Equal("SELECT * FROM Items WHERE OrderId = @id", found.ChildSql);
    }

    [Fact]
    public void Repetition_alone_is_not_enough()
    {
        // Polling, with no list before it; a list on another connection; and far more runs than rows.
        Assert.Empty(Find(Lookups(20)));
        Assert.Empty(Find([Call("SELECT * FROM Orders", 20, session: 61), .. Lookups(20)]));
        Assert.Empty(Find([Call("SELECT * FROM Orders", 6), .. Lookups(40)]));
    }

    [Fact]
    public void Calls_arriving_in_pieces_count_each_case_once_and_are_then_dropped()
    {
        var stream = new NPlusOneStream();
        TracedCall[] calls = [Call("SELECT * FROM Orders", 10), .. Lookups(10), Call("SELECT * FROM Orders", 10), .. Lookups(10)];
        var found = new List<NPlusOneMatch>();
        foreach (var piece in calls.Chunk(3)) found.AddRange(stream.Add(piece, Now));
        // The first case ended when the list ran again; the second may still be arriving.
        Assert.Single(found);
        Assert.Equal(11, stream.Held);
        found.AddRange(stream.Add([], Now.AddSeconds(10)));
        Assert.Equal(2, found.Count);
        Assert.Equal(0, stream.Held);
    }

    [Fact]
    public void Calls_with_nothing_to_follow_are_not_kept()
    {
        var stream = new NPlusOneStream();
        stream.Add(Lookups(500), Now);
        Assert.Equal(0, stream.Held);
    }

    [Theory]
    [InlineData("SELECT * FROM Items WHERE Id = 5 AND Name = 'a?b'")]
    [InlineData("select  *\nfrom Items -- by id\nwhere Id = @id;")]
    public void A_shape_survives_masking_and_layout(string sql) =>
        Assert.Equal(NPlusOneDetector.Shape(sql), NPlusOneDetector.Shape(SqlTextMasker.Mask(sql)!));

    [SqlServerFact]
    public async Task A_real_n_plus_one_is_traced_and_a_poller_is_not()
    {
        var info = new SqlConnectionStringBuilder
        {
            DataSource = $"localhost,{Environment.GetEnvironmentVariable("QUERYLENS_TEST_PORT") ?? "1433"}",
            UserID = "sa", Password = Environment.GetEnvironmentVariable("QUERYLENS_TEST_PASSWORD"),
            InitialCatalog = "master", TrustServerCertificate = true, ApplicationName = "TraceTest"
        };
        await using var adapter = new SqlServerAdapter(new DbConnectionInfo
        {
            Host = "localhost", Port = int.Parse(Environment.GetEnvironmentVariable("QUERYLENS_TEST_PORT") ?? "1433"),
            DatabaseName = "master", Username = "sa", Password = info.Password!, TrustServerCertificate = true
        });
        await adapter.ConnectAsync();
        var trace = new TraceQueries(adapter);
        Assert.True(await trace.CanTraceAsync());

        async Task Run(SqlConnection connection, string sql, int? id = null)
        {
            await using var command = new SqlCommand(sql, connection);
            if (id is { } value) command.Parameters.AddWithValue("@id", value);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) { }
        }

        await trace.StartAsync();
        try
        {
            await using var application = new SqlConnection(info.ConnectionString);
            await using var poller = new SqlConnection(info.ConnectionString + ";Pooling=false");
            await application.OpenAsync();
            await poller.OpenAsync();
            await Run(application, "SELECT TOP (12) object_id FROM sys.all_objects");
            for (var i = 0; i < 12; i++)
            {
                await Run(application, "SELECT name FROM sys.all_objects WHERE object_id = @id", i);
                await Run(poller, "SELECT COUNT(*) FROM sys.databases WHERE database_id = @id", i);
            }
            await Task.Delay(3000);

            var batch = await trace.ReadAsync(mask: true);
            var found = Assert.Single(Find(batch!.Calls));
            Assert.Equal((12L, 12), (found.Rows, found.Runs));
            Assert.Contains("sys.all_objects WHERE object_id = @id", found.ChildSql);
        }
        finally { await trace.StopAsync(); }

        Assert.Null(await trace.ReadAsync(mask: true));
    }
}
