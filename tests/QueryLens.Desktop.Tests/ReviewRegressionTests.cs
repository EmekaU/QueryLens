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

    private static MainWindowViewModel Create(FakeSession fake, HistoryStore? store = null)
    {
        var settings = new SettingsStore();
        settings.Update(new AppSettings { RecordHistory = false });
        var vm = new MainWindowViewModel(new FakeFactory(fake), NullLogger.Instance, settings, store);
        vm.Connection.Username = "test"; vm.Connection.Password = "synthetic";
        return vm;
    }

    [Fact]
    public async Task A_deadlock_read_that_works_does_not_hide_a_failed_query_read()
    {
        var fake = new FakeSession { FailWorkload = true };
        var vm = Create(fake);
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            await vm.Queries.Load;
            await vm.Queries.Deadlocks.DeadlockLoad;
            Assert.True(vm.HasError);
            Assert.True(vm.Workspace.IsStale);

            fake.FailWorkload = false;
            await vm.Queries.RefreshAsync(true);
            await vm.Queries.Deadlocks.DeadlockLoad;
            Assert.False(vm.HasError);
            Assert.False(vm.Workspace.IsStale);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Fact]
    public async Task A_failed_deadlock_read_stays_reported_and_is_tried_again()
    {
        var fake = new FakeSession { FailDeadlocks = true };
        var vm = Create(fake);
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            await vm.Queries.Load;
            await vm.Queries.Deadlocks.DeadlockLoad;
            Assert.True(vm.HasError);
            await vm.Workspace.RefreshLiveAsync(true);
            Assert.True(vm.HasError);

            fake.FailDeadlocks = false;
            await vm.Queries.Deadlocks.RefreshAsync(false);
            Assert.False(vm.HasError);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Fact]
    public async Task A_query_keeps_its_sightings_after_many_newer_requests()
    {
        var folder = Directory.CreateTempSubdirectory("ql-sightings");
        var store = new HistoryStore(Path.Combine(folder.FullName, "history.db"));
        store.AddSample("localhost:1433", [FakeSession.SampleSession(7) with { QueryHash = "0x1234" }], true);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        store.AddSample("localhost:1433", Enumerable.Range(100, 600)
            .Select(i => FakeSession.SampleSession(i) with { QueryHash = "0x9999" }).ToArray(), true);
        var vm = Create(new FakeSession(), store);
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            await vm.Queries.Load;
            Assert.DoesNotContain(vm.Queries.Requests, r => r.Session == 7);
            vm.Queries.Selected = Assert.Single(vm.Queries.Rows);
            await vm.Queries.DetailLoad;
            Assert.Equal(7, Assert.Single(vm.Queries.Sightings).Session);
        }
        finally { await vm.ShutdownAsync(); folder.Delete(true); }
    }

    [Fact]
    public async Task A_deadlock_leaves_the_flags_once_the_range_has_moved_past_it()
    {
        var vm = Create(new FakeSession
        {
            DeadlockData = new([new(DateTime.UtcNow.AddMinutes(-20),
                [new(57, true, "example", "test", "test", "X", 10, "read committed", "SELECT ?", null) { QueryHashes = ["0x1234"] }], [])], 0)
        });
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            await vm.Queries.Deadlocks.DeadlockLoad;
            Assert.Single(vm.Queries.Deadlocks.Involving("example", "0x1234"));
            vm.Queries.Deadlocks.Range = () => (DateTime.UtcNow.AddMinutes(-15), null);
            Assert.Empty(vm.Queries.Deadlocks.Involving("example", "0x1234"));
        }
        finally { await vm.ShutdownAsync(); }
    }
}
