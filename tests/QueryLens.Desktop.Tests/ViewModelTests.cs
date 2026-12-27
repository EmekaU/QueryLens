using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Desktop.ViewModels;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class ViewModelTests
{
    private static MainWindowViewModel Create(FakeFactory factory) => new(factory, NullLogger.Instance)
    { Host = "localhost", Port = "14333", Database = "example", Username = "user", Password = "not-a-real-secret" };

    [Fact]
    public async Task Invalid_input_never_opens_a_connection()
    {
        var factory = new FakeFactory(new FakeSession());
        var vm = Create(factory);
        vm.Port = "999999";
        await vm.ConnectCommand.ExecuteAsync(null);
        Assert.Equal(0, factory.OpenCalls);
        Assert.True(vm.HasError);
        Assert.False(vm.IsConnected);
    }

    [Fact]
    public async Task Connection_clears_password_and_local_filters_make_no_SQL_calls()
    {
        var session = new FakeSession();
        var factory = new FakeFactory(session);
        var vm = Create(factory);
        try
        {
            await vm.ConnectCommand.ExecuteAsync(null);
            Assert.True(vm.IsConnected);
            Assert.Equal("", vm.Password);
            Assert.Equal(2, vm.Sessions.Count);
            var calls = session.LiveCalls;
            vm.SearchText = "otherapp";
            Assert.Equal(52, Assert.Single(vm.Sessions).Id);
            vm.SearchText = "";
            vm.AttentionOnly = true;
            Assert.Equal(52, Assert.Single(vm.Sessions).Id);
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
            await vm.ConnectCommand.ExecuteAsync(null);
            session.FailLive = true;
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.True(vm.IsStale);
            Assert.False(vm.AutoRefresh);
            Assert.True(vm.HasError);
            Assert.Equal(2, vm.Sessions.Count);
            Assert.DoesNotContain("test collection failure", vm.ErrorMessage);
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
            await vm.ConnectCommand.ExecuteAsync(null);
            Assert.True(vm.IsConnected);
            Assert.Equal("—", vm.ActiveCount);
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
        await vm.ConnectCommand.ExecuteAsync(null);
        session.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        await vm.DisconnectCommand.ExecuteAsync(null);
        await refresh;
        Assert.Equal(1, factory.Disposals);
        Assert.False(vm.IsConnected);
        Assert.Empty(vm.Sessions);
        Assert.False(vm.IsBusy);
        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task Page_navigation_loads_only_that_section_and_on_demand_tabs_stay_idle()
    {
        var session = new FakeSession();
        var vm = Create(new FakeFactory(session));
        try
        {
            await vm.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            // Fake methods complete synchronously; navigation completes the sample immediately.
            Assert.Single(vm.Queries);
            Assert.Equal(1, session.WorkloadCalls);
            Assert.Equal(0, session.StorageCalls);
            vm.WorkloadTabIndex = 1;
            await vm.HistoryLoad;
            Assert.Equal(1, session.HistoryCalls);
            vm.PageIndex = 3;
            Assert.Single(vm.Tables);
            vm.StorageTabIndex = 2;
            // Opening the tab loads it; there is nothing to press.
            await vm.IndexLoad;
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
            await vm.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 4;
            vm.MaskSql = false;
            Assert.Empty(vm.Sessions);
            Assert.True(vm.IsUnmasked);
            var calls = session.LiveCalls;
            vm.PageIndex = 1;
            Assert.Equal(calls + 1, session.LiveCalls);
            Assert.Equal(2, vm.Sessions.Count);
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
    public async Task History_uses_the_chosen_time_range_and_ranks_locally()
    {
        var session = new FakeSession();
        var vm = Create(new FakeFactory(session));
        try
        {
            await vm.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            vm.WorkloadTabIndex = 1;
            // Opening the tab loads it, and so does every change to the range.
            Assert.Equal(1, session.HistoryCalls);
            vm.HistoryRangeIndex = 4;
            (vm.HistoryFromDate, vm.HistoryFromTime) = (new DateTime(2026, 3, 2), new TimeSpan(9, 0, 0));
            (vm.HistoryToDate, vm.HistoryToTime) = (new DateTime(2026, 3, 2), new TimeSpan(8, 0, 0));
            Assert.Empty(vm.History);
            vm.HistoryToTime = new TimeSpan(10, 30, 0);
            await vm.HistoryLoad;
            var calls = session.HistoryCalls;
            Assert.Equal(new DateTime(2026, 3, 2, 9, 0, 0), session.HistoryRange.From.LocalDateTime);
            Assert.Equal(new DateTime(2026, 3, 2, 10, 30, 0), session.HistoryRange.To.LocalDateTime);
            Assert.Equal(1, vm.History[0].Id);
            vm.HistoryRankingIndex = 5;
            Assert.Equal(2, vm.History[0].Id);
            Assert.Equal(calls, session.HistoryCalls);
            vm.HistoryRangeIndex = 0;
            Assert.Equal(calls + 1, session.HistoryCalls);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Fact]
    public async Task Reconnect_has_a_fresh_capture_and_disposes_each_scope()
    {
        var factory = new FakeFactory(new FakeSession());
        var vm = Create(factory);
        await vm.ConnectCommand.ExecuteAsync(null);
        await vm.DisconnectCommand.ExecuteAsync(null);
        Assert.Empty(vm.Sessions);
        vm.Password = "new-in-memory-password";
        await vm.ConnectCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal(2, factory.OpenCalls);
        await vm.ShutdownAsync();
        Assert.Equal(2, factory.Disposals);
    }
}
