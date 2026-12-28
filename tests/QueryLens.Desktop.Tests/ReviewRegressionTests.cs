using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Desktop.Services;
using QueryLens.Desktop.ViewModels;
using QueryLens.History;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class ReviewRegressionTests
{
    [Fact]
    public async Task Masking_change_during_deadlock_persistence_discards_the_old_result()
    {
        var folder = Directory.CreateTempSubdirectory("ql-review");
        var store = new HistoryStore(Path.Combine(folder.FullName, "history.db"));
        var settings = new SettingsStore();
        settings.Update(new AppSettings { RecordHistory = false });
        var fake = new FakeSession();
        var vm = new MainWindowViewModel(new FakeFactory(fake), NullLogger.Instance, settings, store);
        vm.Connection.Username = "test"; vm.Connection.Password = "synthetic";
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 4;
            vm.Settings.MaskSql = false;
            fake.DeadlockData = new([new(DateTime.UtcNow,
                [new(57, true, "example", "test", "test", "X", 10, "read committed", "SELECT 'synthetic-private-value'", null)], [])], 0);
            // Hold the storage gate to deterministically pause the final asynchronous persistence step.
            var sync = typeof(HistoryStore).GetField("_sync", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(store)!;
            Task loading;
            Monitor.Enter(sync);
            try
            {
                loading = vm.Queries.Deadlocks.RefreshAsync(true);
                vm.Settings.MaskSql = true;
                Assert.Empty(vm.Queries.Deadlocks.Rows);
            }
            finally { Monitor.Exit(sync); }
            await loading;
            Assert.True(vm.Settings.MaskSql);
            Assert.Empty(vm.Queries.Deadlocks.Rows);
        }
        finally { await vm.ShutdownAsync(); folder.Delete(true); }
    }
}
