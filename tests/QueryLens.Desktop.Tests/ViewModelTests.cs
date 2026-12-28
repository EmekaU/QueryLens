using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Desktop.ViewModels;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class ViewModelTests
{
    private static MainWindowViewModel Create(FakeFactory factory)
    {
        var vm = new MainWindowViewModel(factory, NullLogger.Instance);
        (vm.Connection.Host, vm.Connection.Port, vm.Connection.Database, vm.Connection.Username, vm.Connection.Password) =
            ("localhost", "14333", "example", "user", "not-a-real-secret");
        return vm;
    }

    [Fact]
    public async Task Invalid_input_never_opens_a_connection()
    {
        var factory = new FakeFactory(new FakeSession());
        var vm = Create(factory);
        vm.Connection.Port = "999999";
        await vm.Connection.ConnectCommand.ExecuteAsync(null);
        Assert.Equal(0, factory.OpenCalls);
        Assert.True(vm.HasError);
        Assert.False(vm.Workspace.IsConnected);
    }

    [Fact]
    public async Task Connection_clears_password_and_local_filters_make_no_SQL_calls()
    {
        var session = new FakeSession();
        var factory = new FakeFactory(session);
        var vm = Create(factory);
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            Assert.True(vm.Workspace.IsConnected);
            Assert.Equal("", vm.Connection.Password);
            Assert.Equal(2, vm.Activity.Sessions.Count);
            var calls = session.LiveCalls;
            vm.Activity.SearchText = "otherapp";
            Assert.Equal(52, Assert.Single(vm.Activity.Sessions).Id);
            vm.Activity.SearchText = "";
            vm.Activity.AttentionOnly = true;
            Assert.Equal(52, Assert.Single(vm.Activity.Sessions).Id);
            Assert.Equal(calls, session.LiveCalls);
            Assert.Equal(0, session.WorkloadCalls);
            Assert.Equal(0, session.StorageCalls);
        }
        finally { await vm.ShutdownAsync(); }
        Assert.Equal(1, factory.Disposals);
    }

    [Fact]
    public async Task Failed_refresh_preserves_last_sample_and_pauses_polling()
    {
        var session = new FakeSession();
        var vm = Create(new FakeFactory(session));
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            session.FailLive = true;
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.True(vm.Workspace.IsStale);
            Assert.False(vm.Workspace.AutoRefresh);
            Assert.True(vm.HasError);
            Assert.Equal(2, vm.Activity.Sessions.Count);
            Assert.DoesNotContain("test collection failure", vm.Workspace.ErrorMessage);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Fact]
    public async Task Missing_permission_does_not_look_like_zero_activity()
    {
        var session = new FakeSession { Permission = false };
        var vm = Create(new FakeFactory(session));
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            Assert.True(vm.Workspace.IsConnected);
            Assert.Equal("—", vm.Overview.ActiveCount);
            Assert.True(vm.HasNotice);
            Assert.Equal(0, session.LiveCalls);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Fact]
    public async Task Disconnect_cancels_collection_before_disposing_and_clears_rows()
    {
        var session = new FakeSession();
        var factory = new FakeFactory(session);
        var vm = Create(factory);
        await vm.Connection.ConnectCommand.ExecuteAsync(null);
        session.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.Workspace.IsBusy);
        await vm.DisconnectCommand.ExecuteAsync(null);
        await refresh;
        Assert.Equal(1, factory.Disposals);
        Assert.False(vm.Workspace.IsConnected);
        Assert.Empty(vm.Activity.Sessions);
        Assert.False(vm.Workspace.IsBusy);
        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task Page_navigation_loads_only_that_section_and_on_demand_tabs_stay_idle()
    {
        var session = new FakeSession();
        var vm = Create(new FakeFactory(session));
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            // Fake methods complete synchronously; navigation completes the sample immediately.
            Assert.Single(vm.Queries.Rows);
            Assert.Equal(1, session.WorkloadCalls);
            Assert.Equal(0, session.StorageCalls);
            Assert.Equal(0, session.HistoryCalls);
            // Seven days is further back than QueryLens keeps, so Query Store is read.
            vm.Queries.RangeIndex = 5;
            await vm.Queries.Load;
            Assert.Equal(1, session.HistoryCalls);
            vm.PageIndex = 3;
            Assert.Single(vm.Storage.Tables);
            vm.Storage.TabIndex = 2;
            // Opening the tab loads it; there is nothing to press.
            await vm.Storage.IndexLoad;
            Assert.Equal(1, session.IndexCalls);
            Assert.True(vm.RefreshCommand.CanExecute(null));
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.Equal(2, session.IndexCalls);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Fact]
    public async Task Changing_masking_drops_collected_rows_and_collects_again()
    {
        var session = new FakeSession();
        var vm = Create(new FakeFactory(session));
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 4;
            vm.Settings.MaskSql = false;
            Assert.Empty(vm.Activity.Sessions);
            Assert.True(vm.Settings.IsUnmasked);
            var calls = session.LiveCalls;
            vm.PageIndex = 1;
            Assert.Equal(calls + 1, session.LiveCalls);
            Assert.Equal(2, vm.Activity.Sessions.Count);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Fact]
    public void Saved_settings_reload_but_masking_always_starts_on()
    {
        var folder = Directory.CreateTempSubdirectory("querylens-settings");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            new Services.SettingsStore(path).Update(new() { MaskSql = false, RefreshSeconds = 30, Tables = 7 });
            var loaded = new Services.SettingsStore(path).Current;
            Assert.True(loaded.MaskSql);
            Assert.Equal(30, loaded.RefreshSeconds);
            Assert.Equal(200, loaded.Tables);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task The_time_range_picks_where_queries_come_from()
    {
        var session = new FakeSession();
        var vm = Create(new FakeFactory(session));
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            // Everything cached is the plan cache.
            Assert.Equal(1, session.WorkloadCalls);
            Assert.Equal(0, session.HistoryCalls);
            var queries = vm.Queries;
            queries.RangeIndex = 6;
            var calls = session.HistoryCalls;
            (queries.FromDate, queries.FromTime) = (new DateTime(2026, 3, 2), new TimeSpan(9, 0, 0));
            (queries.ToDate, queries.ToTime) = (new DateTime(2026, 3, 2), new TimeSpan(8, 0, 0));
            Assert.Empty(queries.Rows);
            queries.ToTime = new TimeSpan(10, 30, 0);
            await queries.Load;
            Assert.True(session.HistoryCalls > calls);
            calls = session.HistoryCalls;
            Assert.Equal(new DateTime(2026, 3, 2, 9, 0, 0), session.HistoryRange.From.LocalDateTime);
            Assert.Equal(new DateTime(2026, 3, 2, 10, 30, 0), session.HistoryRange.To.LocalDateTime);
            Assert.Equal("0x1", queries.Rows[0].Hash);
            queries.RangeIndex = 1;
            await queries.Load;
            // With nothing recorded, Query Store fills in.
            Assert.Equal(calls + 1, session.HistoryCalls);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Fact]
    public async Task The_time_range_also_limits_deadlocks()
    {
        var session = new FakeSession
        {
            DeadlockData = new([new(DateTime.UtcNow.AddMinutes(-5), [], []), new(DateTime.UtcNow.AddHours(-2), [], [])], 0)
        };
        var vm = Create(new FakeFactory(session));
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            var queries = vm.Queries;
            queries.TabIndex = QueryLens.Desktop.ViewModels.QueriesViewModel.DeadlocksTab;
            await queries.Deadlocks.DeadlockLoad;
            Assert.True(queries.HasRange);
            Assert.Equal(2, queries.Deadlocks.Rows.Count);
            queries.RangeIndex = 2;
            await queries.Deadlocks.DeadlockLoad;
            Assert.Single(queries.Deadlocks.Rows);
            queries.RangeIndex = 0;
            await queries.Deadlocks.DeadlockLoad;
            Assert.Equal(2, queries.Deadlocks.Rows.Count);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Fact]
    public async Task Reconnect_has_a_fresh_capture_and_disposes_each_scope()
    {
        var factory = new FakeFactory(new FakeSession());
        var vm = Create(factory);
        await vm.Connection.ConnectCommand.ExecuteAsync(null);
        await vm.DisconnectCommand.ExecuteAsync(null);
        Assert.Empty(vm.Activity.Sessions);
        vm.Connection.Password = "new-in-memory-password";
        await vm.Connection.ConnectCommand.ExecuteAsync(null);
        Assert.True(vm.Workspace.IsConnected);
        Assert.Equal(2, factory.OpenCalls);
        await vm.ShutdownAsync();
        Assert.Equal(2, factory.Disposals);
    }
}
