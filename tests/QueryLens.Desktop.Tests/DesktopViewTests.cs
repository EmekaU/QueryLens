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
        var vm = new MainWindowViewModel(new FakeFactory(new FakeSession()), NullLogger.Instance, historyStore: history)
        { Username = "user", Password = "test-password", Database = "example" };
        var window = new MainWindow(vm, NullLogger.Instance);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "QueryLens · Connect to server");
        SaveFrame(window, "connection.png");

        await vm.ConnectCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsConnected);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("1 session is blocked") == true);
        SaveFrame(window, "overview.png");

        for (var page = 1; page < 5; page++)
        {
            vm.PageIndex = page;
            Dispatcher.UIThread.RunJobs();
            SaveFrame(window, $"page-{page}.png");
        }
        vm.PageIndex = 3;
        vm.StorageTabIndex = 2;
        await vm.IndexLoad;
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, "indexes.png");
        vm.PageIndex = 2;
        Dispatcher.UIThread.RunJobs();
        vm.SelectedQuery = vm.Queries[0];
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Average page reads");
        SaveFrame(window, "measurements.png");
        vm.WorkloadTabIndex = 1;
        vm.HistoryRangeIndex = 4;
        await vm.HistoryLoad;
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, "history.png");
        vm.PageIndex = 0;
        history.AddSample("localhost:1433", [FakeSession.SampleSession(), FakeSession.SampleSession(52, "OtherApp", "LCK_M_S", 51)], true);
        // Opening the page and choosing a range are enough; there is nothing to press.
        vm.RecordedRangeIndex = 2;
        vm.PageIndex = 1;
        await vm.RecordedLoad;
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.RecordedRequests.Count >= 2);
        Assert.True(vm.HasGaps);
        vm.SelectedRequest = vm.RecordedRequests[0];
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, "recorded.png");
        vm.BlockedOnly = false;
        vm.PageIndex = 0;
        await vm.OverviewLoad;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(30, vm.Timeline.Count);
        Assert.Contains(vm.Timeline, b => b.BlockedHeight > 0);
        SaveFrame(window, "overview-history.png");
        vm.OpenTimelineCommand.Execute(vm.Timeline[^1]);
        Assert.Equal(1, vm.PageIndex);
        await vm.RecordedLoad;
        Assert.NotEmpty(vm.RecordedRequests);
        vm.RecordedRangeIndex = 2;
        vm.BlockedOnly = true;
        await vm.RecordedLoad;
        Assert.All(vm.RecordedRequests, r => Assert.NotEqual("—", r.Blocker));
        Assert.NotEmpty(vm.RecordedRequests);
        vm.RecordedRangeIndex = 5;
        await vm.RecordedLoad;
        Assert.NotEmpty(vm.RecordedRequests);
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, "custom-range.png");
        // Moving the range changes the results without pressing anything.
        vm.RecordedToDate = vm.RecordedFromDate!.Value.AddDays(-1);
        await vm.RecordedLoad;
        Assert.Empty(vm.RecordedRequests);
        vm.RecordedRangeIndex = 0;
        Assert.All(vm.Sessions, r => Assert.True(r.IsBlocked));
        Assert.NotEmpty(vm.Sessions);
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, "live-blocked.png");
        await vm.ShutdownAsync();
        window.Close();
        folder.Delete(true);
    }

    [AvaloniaFact]
    public async Task Dependency_registration_resolves_the_window_without_opening_SQL()
    {
        await using var provider = new ServiceCollection().AddQueryLens().BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var window = provider.GetRequiredService<MainWindow>();
        var vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
        Assert.False(vm.IsConnected);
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
