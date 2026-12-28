using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Desktop.Services;
using QueryLens.Desktop.ViewModels;
using QueryLens.History;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class BatchEvidenceTests
{
    [Fact]
    public async Task A_later_statement_gets_explicit_batch_context_not_a_claim_it_was_blocked()
    {
        var folder = Directory.CreateTempSubdirectory("ql-batch");
        var store = new HistoryStore(Path.Combine(folder.FullName, "history.db"));
        var first = FakeSession.SampleSession(wait: "LCK_M_S", blocker: 88) with { QueryHash = "0x9999" };
        store.AddSample("localhost:1433", [first], true);
        store.AddSample("localhost:1433", [first with { QueryHash = "0x1234", WaitType = null, BlockingSessionId = null }], true);
        var settings = new SettingsStore();
        settings.Update(new AppSettings { RecordHistory = false });
        var vm = new MainWindowViewModel(new FakeFactory(new FakeSession()), NullLogger.Instance, settings, store);
        vm.Connection.Username = "test"; vm.Connection.Password = "synthetic";
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            await vm.Queries.Load;
            await vm.Queries.Deadlocks.DeadlockLoad;
            vm.Queries.Selected = Assert.Single(vm.Queries.Rows);
            await vm.Queries.DetailLoad;
            Assert.Equal(88, Assert.Single(vm.Queries.Sightings).Source.BlockedBy);
            Assert.Contains("Batch-level evidence only", vm.Queries.SightingSummary);
            Assert.Contains("another statement", vm.Queries.SightingSummary);
            Assert.Contains("whole request", vm.Queries.SightingSummary);
            Assert.StartsWith("Batch", vm.Queries.WaitsHeader);
        }
        finally { await vm.ShutdownAsync(); folder.Delete(true); }
    }
}
