using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;
using QueryLens.Desktop.Services;
using QueryLens.Desktop.ViewModels;
using QueryLens.History;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class NPlusOneTabTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("querylens-patterns");
    private HistoryStore History => new(Path.Combine(_folder.FullName, "history.db"));

    public void Dispose() => _folder.Delete(true);

    // The cached sample query, "SELECT ?", run once for each of twelve orders.
    private static TracedCall[] Calls(long first = 1)
    {
        var at = DateTime.UtcNow;
        return [NPlusOneDetector.Read(60, first, at, 12, "SELECT * FROM dbo.Orders", true)!,
            .. Enumerable.Range(1, 12).Select(i => NPlusOneDetector.Read(60, first + i, at, 1, $"SELECT {i}", true)!)];
    }

    private async Task<MainWindowViewModel> ConnectedAsync(FakeSession fake, bool detect = true)
    {
        var vm = new MainWindowViewModel(new FakeFactory(fake), NullLogger.Instance, historyStore: History);
        vm.Queries.NPlusOne.ReadEvery = TimeSpan.FromMilliseconds(20);
        vm.Settings.RecordHistory = true;
        vm.Settings.DetectNPlusOne = detect;
        vm.Connection.Host = "localhost"; vm.Connection.Database = "example"; vm.Connection.Username = "sa"; vm.Connection.Password = "test";
        await vm.Connection.ConnectCommand.ExecuteAsync(null);
        return vm;
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.True(done());
    }

    [AvaloniaFact]
    public async Task Findings_are_saved_listed_and_flag_the_query()
    {
        // The list runs again, which completes the first case.
        var fake = new FakeSession { Calls = [.. Calls(), .. Calls(100)] };
        var vm = await ConnectedAsync(fake);
        var window = new MainWindow(vm, NullLogger.Instance) { Width = 1280, Height = 800 };
        window.Show();
        await Until(() => vm.Queries.NPlusOne.All.Count > 0);
        Assert.Contains("N+1 trace running", vm.SidebarNote);

        vm.Queries.RangeIndex = 0;
        vm.PageIndex = 2;
        await vm.Queries.Load;
        Assert.Contains("N+1", vm.Queries.Rows[0].Flag);
        vm.Queries.Selected = vm.Queries.Rows[0];
        Assert.Equal("Patterns (N+1)", vm.Queries.PatternsHeader);
        Assert.Contains("SELECT * FROM dbo.Orders", vm.Queries.PatternSummary);

        vm.Queries.TabIndex = QueriesViewModel.NPlusOneTab;
        Dispatcher.UIThread.RunJobs();
        var row = Assert.Single(vm.Queries.NPlusOne.Rows);
        Assert.Equal((12L, 12), (row.Rows, row.Runs));
        if (Environment.GetEnvironmentVariable("QUERYLENS_SCREENSHOTS") is { } folder)
        {
            Directory.CreateDirectory(folder);
            window.CaptureRenderedFrame()!.Save(Path.Combine(folder, "nplusone.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        vm.Queries.SearchText = "nothing like this";
        Assert.Empty(vm.Queries.NPlusOne.Rows);

        await vm.DisconnectCommand.ExecuteAsync(null);
        Assert.False(fake.Tracing);
        // The second case completed on disconnect, and both are still there afterwards.
        var saved = Assert.Single(History.ReadPatterns("localhost:1433", DateTimeOffset.Now.AddHours(-1), DateTimeOffset.Now, true));
        Assert.Equal(2, saved.Times);
        await vm.ShutdownAsync();
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_setting_starts_and_stops_the_trace()
    {
        var fake = new FakeSession();
        var vm = await ConnectedAsync(fake, detect: false);
        Assert.False(fake.Tracing);
        vm.Settings.DetectNPlusOne = true;
        await Until(() => fake.Tracing);
        vm.Settings.DetectNPlusOne = false;
        await Until(() => !fake.Tracing && !vm.Queries.NPlusOne.IsTracing);
        Assert.Equal((1, 1), (fake.TraceStarts, fake.TraceStops));
        await vm.ShutdownAsync();
    }

    [AvaloniaFact]
    public async Task A_login_without_permission_is_told_what_is_needed()
    {
        var fake = new FakeSession { MayTrace = false };
        var vm = await ConnectedAsync(fake);
        await Until(() => vm.Queries.NPlusOne.Status.Contains("ALTER ANY EVENT SESSION"));
        Assert.Equal((0, 0), (fake.TraceStarts, fake.TraceStops));
        await vm.ShutdownAsync();
    }

    [Fact]
    public void Repeats_in_an_hour_share_a_row_and_old_ones_are_pruned()
    {
        var clock = new Clock();
        var history = new HistoryStore(Path.Combine(_folder.FullName, "prune.db"), clock);
        var match = new NPlusOneMatch(clock.Now.UtcDateTime, "SELECT A", "SELECT a", "SELECT B", "SELECT b", 10, 10);
        history.AddPatterns("s", "example", [match, match with { Rows = 30, Runs = 30 }, match], true);
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_folder.FullName, "prune.db")};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT (SELECT COUNT(*) FROM patterns) || ',' || (SELECT COUNT(*) FROM texts)";
            Assert.Equal("1,2", command.ExecuteScalar());
        }
        history.Prune();
        var found = Assert.Single(history.ReadPatterns("s", clock.Now.AddHours(-1), clock.Now, true));
        Assert.Equal((3L, 30L, 30), (found.Times, found.Rows, found.Runs));
        clock.Now = clock.Now.AddDays(4);
        history.Prune();
        Assert.Empty(history.ReadPatterns("s", clock.Now.AddDays(-10), clock.Now, true));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2027, 1, 1, 12, 30, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
