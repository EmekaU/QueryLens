using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Desktop.Services;
using QueryLens.Desktop.ViewModels;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(QueryLens.Desktop.Tests.TestAppBuilder))]

namespace QueryLens.Desktop.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class DesktopViewTests
{
    [AvaloniaFact]
    public async Task Views_render_disconnected_and_connected_without_a_database()
    {
        var folder = Directory.CreateTempSubdirectory("querylens-view");
        var history = new QueryLens.History.HistoryStore(Path.Combine(folder.FullName, "history.db"));
        var fake = new FakeSession();
        var vm = new MainWindowViewModel(new FakeFactory(fake), NullLogger.Instance, historyStore: history);
        (vm.Connection.Username, vm.Connection.Password, vm.Connection.Database) = ("user", "test-password", "example");
        var window = new MainWindow(vm, NullLogger.Instance);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "QueryLens · Connect to server");
        SaveFrame(window, "connection.png");

        await vm.Connection.ConnectCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Workspace.IsConnected);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("1 session is blocked") == true);
        SaveFrame(window, "overview.png");

        for (var page = 1; page < 5; page++)
        {
            vm.PageIndex = page;
            Dispatcher.UIThread.RunJobs();
            SaveFrame(window, $"page-{page}.png");
        }
        vm.PageIndex = 3;
        vm.Storage.TabIndex = 2;
        await vm.Storage.IndexLoad;
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, "indexes.png");
        var queries = vm.Queries;
        vm.PageIndex = 2;
        await queries.Load;
        Dispatcher.UIThread.RunJobs();
        queries.Selected = queries.Rows[0];
        Dispatcher.UIThread.RunJobs();
        // Columns can be widened, and hovering a cell shows all of it.
        var grid = window.GetVisualDescendants().OfType<DataGrid>().First(g => g.IsEffectivelyVisible);
        Assert.True(grid.CanUserResizeColumns);
        var cell = grid.GetVisualDescendants().OfType<DataGridCell>().SelectMany(c => c.GetVisualDescendants().OfType<TextBlock>())
            .First(t => t.Text == queries.Rows[0].Preview);
        Assert.Equal(cell.Text, ToolTip.GetTip(cell));
        SaveFrame(window, "queries-sql.png");
        SelectDetail(window, "Measurements");
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Average page reads");
        SaveFrame(window, "measurements.png");
        queries.RangeIndex = 6;
        await queries.Load;
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, "query-store.png");

        var created = new DateTime(2026, 1, 1, 11, 0, 0);
        fake.Counters = [new("1:0x1", "example", 40, 0, 2_000_000, 48_000, created, "SELECT * FROM dbo.Orders WHERE CustomerId = ?")];
        queries.TabIndex = QueriesViewModel.CompareTab;
        await queries.Compare.SaveBaselineCommand.ExecuteAsync(null);
        fake.Counters = [new("1:0x1", "example", 60, 0, 2_100_000, 48_400, created, "SELECT * FROM dbo.Orders WHERE CustomerId = ?")];
        await queries.Compare.CompareCommand.ExecuteAsync(null);
        queries.Compare.SelectedComparison = queries.Compare.Comparisons[0];
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "−98%");
        SaveFrame(window, "compare.png");

        // One side of the deadlock is the cached sample query, hash 0x1234.
        fake.DeadlockData = new([new(DateTime.UtcNow,
            [new(57, true, "example", "Shop", "app", "X", 2000, "read committed (2)", "UPDATE dbo.Orders SET Total = ? WHERE OrderId = ?", null) { QueryHashes = ["0x1234"] },
             new(60, false, "example", "Shop", "app", "X", 1500, "read committed (2)", "UPDATE dbo.Customers SET Name = ? WHERE Id = ?", null)],
            [new("keylock", "example.dbo.Orders", "PK_Orders", [new(60, "X")], [new(57, "X")])])], 0);
        queries.TabIndex = QueriesViewModel.DeadlocksTab;
        await queries.Deadlocks.DeadlockLoad;
        queries.Deadlocks.Selected = Assert.Single(queries.Deadlocks.Rows);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("rolled back as the victim", queries.Deadlocks.Selected.Details);
        SaveFrame(window, "deadlocks.png");

        var seen = new DateTime(2026, 1, 1, 9, 0, 0);
        for (var minute = 0; minute < 3; minute++)
            history.AddReading("localhost:1433", new(seen.AddHours(3).AddMinutes(minute),
                [new("5:0x9999", "example", 1 + minute, 0, 1000, 10, seen, "SELECT OrderId FROM dbo.Orders WHERE CustomerId = ?"),
                 new("5:0x1234", "example", 5 + 100 * minute, 0, (5 + 100 * minute) * 800, 100 * minute, seen, "SELECT * FROM dbo.OrderLines WHERE OrderId = ?", 4)], [], true));
        history.AddSample("localhost:1433", [FakeSession.SampleSession() with { QueryHash = "0x1234" },
            FakeSession.SampleSession(52, "OtherApp", "LCK_M_S", 51) with { QueryHash = "0x1234" }], true);
        queries.TabIndex = QueriesViewModel.QueriesTab;
        queries.RangeIndex = 2;
        await queries.Load;
        // A new range reads its deadlocks afresh, after the queries.
        await queries.Deadlocks.DeadlockLoad;
        Dispatcher.UIThread.RunJobs();
        Assert.True(queries.HasGaps);
        var repeated = Assert.Single(queries.Rows, r => r.IsChatty);
        // Everything known about the query is flagged in the list and gathered below it.
        Assert.Equal("Chatty · Deadlock", repeated.Flag);
        Assert.Equal(4, repeated.MaxDop);
        queries.Selected = repeated;
        await queries.DetailLoad;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, queries.Sightings.Count);
        Assert.Equal("Batch waits & blocking (1)", queries.WaitsHeader);
        Assert.Equal("Deadlocks (1)", queries.DeadlocksHeader);
        Assert.Equal("Patterns (chatty)", queries.PatternsHeader);
        SelectDetail(window, "Batch waits & blocking (1)");
        SaveFrame(window, "query-waits.png");
        SelectDetail(window, "Patterns (chatty)");
        SaveFrame(window, "query-pattern.png");
        SelectDetail(window, "Deadlocks (1)");
        SaveFrame(window, "query-deadlock.png");
        queries.FlaggedOnly = true;
        Assert.All(queries.Rows, r => Assert.NotEqual("", r.Flag));
        queries.FlaggedOnly = false;

        queries.TabIndex = QueriesViewModel.RanTab;
        Dispatcher.UIThread.RunJobs();
        queries.SelectedRequest = queries.Requests[0];
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, "request-history.png");

        vm.PageIndex = 0;
        await vm.Overview.OverviewLoad;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(30, vm.Overview.Timeline.Count);
        Assert.Contains(vm.Overview.Timeline, b => b.BlockedHeight > 0);
        SaveFrame(window, "overview-history.png");
        vm.Overview.OpenTimelineCommand.Execute(vm.Overview.Timeline[^1]);
        Assert.Equal(2, vm.PageIndex);
        await queries.Load;
        Assert.Equal(QueriesViewModel.RanTab, queries.TabIndex);
        Assert.NotEmpty(queries.Requests);
        queries.BlockedOnly = true;
        Assert.NotEmpty(queries.Requests);
        Assert.All(queries.Requests, r => Assert.NotEqual("—", r.Blocker));
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, "custom-range.png");
        // Moving the range changes the results without pressing anything.
        queries.ToDate = queries.FromDate!.Value.AddDays(-1);
        Assert.Empty(queries.Requests);
        Assert.True(queries.NoRequests);
        Assert.Contains("Quick queries usually finish unseen", queries.NoRequestsText);
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, "no-requests.png");
        vm.Overview.OpenAttentionCommand.Execute(new AttentionRow("Blocked", "", 52, true));
        Assert.Equal(1, vm.PageIndex);
        Assert.Equal(52, vm.Activity.SelectedSession?.Id);
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, "live.png");
        await vm.ShutdownAsync();
        window.Close();
        folder.Delete(true);
    }

    // The tabs under a selected query.
    private static void SelectDetail(Window window, string header)
    {
        var tab = window.GetVisualDescendants().OfType<TabItem>().First(t => Equals(t.Header, header));
        tab.IsSelected = true;
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Dependency_registration_resolves_the_window_without_opening_SQL()
    {
        await using var provider = new ServiceCollection().AddQueryLens().BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var window = provider.GetRequiredService<MainWindow>();
        var vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
        Assert.False(vm.Workspace.IsConnected);
        await vm.ShutdownAsync();
    }

    private static void SaveFrame(Window window, string name)
    {
        // Optional local visual-review artifacts; no credentials or database data are used.
        var directory = Environment.GetEnvironmentVariable("QUERYLENS_SCREENSHOTS");
        if (directory is null) return;
        Directory.CreateDirectory(directory);
        using var bitmap = window.CaptureRenderedFrame();
        Assert.NotNull(bitmap);
        bitmap.Save(Path.Combine(directory, name), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}
