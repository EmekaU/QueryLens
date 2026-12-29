using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Desktop.Services;
using QueryLens.Desktop.ViewModels;
using QueryLens.History;
using Xunit;

namespace QueryLens.Desktop.Tests;

public class ReconnectTests
{
    private static async Task<MainWindowViewModel> Connected(FakeSession fake)
    {
        var settings = new SettingsStore();
        settings.Update(new AppSettings { RecordHistory = false });
        var vm = new MainWindowViewModel(new FakeFactory(fake), NullLogger.Instance, settings);
        vm.Connection.Username = "test"; vm.Connection.Password = "synthetic";
        await vm.Connection.ConnectCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public async Task A_failed_read_on_an_open_connection_does_not_offer_reconnect()
    {
        var fake = new FakeSession();
        var vm = await Connected(fake);
        fake.FailLive = true;
        await vm.Workspace.RefreshLiveAsync(true);

        Assert.False(vm.Workspace.IsLost);
        Assert.False(vm.ReconnectCommand.CanExecute(null));
        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task A_dropped_connection_offers_reconnect_until_it_works()
    {
        var fake = new FakeSession();
        var vm = await Connected(fake);
        fake.Dropped = fake.FailLive = true;
        await vm.Workspace.RefreshLiveAsync(true);
        Assert.True(vm.Workspace.IsLost);
        Assert.True(vm.ReconnectCommand.CanExecute(null));
        Assert.Equal("CONNECTION LOST", vm.MonitoringLabel);

        fake.FailReconnect = true;
        await vm.ReconnectCommand.ExecuteAsync(null);
        Assert.True(vm.Workspace.IsLost);
        Assert.True(vm.Workspace.ReconnectFailed);
        Assert.StartsWith("Could not reconnect.", vm.Workspace.ErrorMessage);
        Assert.True(vm.DisconnectCommand.CanExecute(null));

        fake.FailReconnect = fake.FailLive = false;
        await vm.ReconnectCommand.ExecuteAsync(null);
        Assert.False(vm.Workspace.IsLost);
        Assert.True(vm.Workspace.AutoRefresh);
        Assert.Equal("", vm.Workspace.ErrorMessage);
        Assert.Equal(2, fake.Reconnects);
        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task Recorder_waits_while_the_connection_is_down()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var fake = new FakeSession { Dropped = true };
            var recorder = new HistoryRecorder(fake, new HistoryStore(Path.Combine(folder.FullName, "history.db")),
                "server", () => true, NullLogger.Instance);
            await recorder.TickAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, fake.LiveCalls);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
