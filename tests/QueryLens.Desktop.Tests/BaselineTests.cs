using Microsoft.Extensions.Logging.Abstractions;
using QueryLens.Data.Models;
using QueryLens.Desktop.Services;
using QueryLens.Desktop.ViewModels;
using QueryLens.History;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class BaselineTests : IDisposable
{
    private static readonly DateTime SavedAt = new(2026, 1, 1, 12, 0, 0);
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("querylens-baseline");
    private string FilePath => Path.Combine(_folder.FullName, "baselines.json");
    public void Dispose() => _folder.Delete(true);

    private static QueryCounter Counter(string key, long runs, long reads, long microseconds, int createdMinutes = -10, string? sql = "SELECT ?") =>
        new(key, "example", runs, 0, microseconds, reads, SavedAt.AddMinutes(createdMinutes), sql);

    [Fact]
    public void Compares_each_run_before_the_baseline_with_each_run_since()
    {
        var baseline = new Baseline(SavedAt, DateTimeOffset.UtcNow,
        [
            Counter("faster", 10, 1000, 50_000), Counter("recompiled", 10, 1000, 50_000), Counter("idle", 3, 30, 300),
            Counter("partial", 10, 100, 100), Counter("gone", 2, 20, 200)
        ]);
        var rows = BaselineComparison.Compare(baseline,
        [
            Counter("faster", 14, 1100, 58_000),
            Counter("recompiled", 2, 40, 4_000, createdMinutes: 1),
            Counter("idle", 3, 30, 300), Counter("partial", 4, 40, 40),
            Counter("new", 5, 5, 5, createdMinutes: 2), Counter("unknown", 9, 9, 9)
        ]).ToDictionary(r => r.Key);

        Assert.Equal(new Work(4, 100, 8_000), rows["faster"].Since);
        // A plan cached after the baseline counts only its own runs, even though totals went down.
        Assert.Equal(new Work(2, 40, 4_000), rows["recompiled"].Since);
        Assert.Equal(ComparisonState.NotRun, rows["idle"].State);
        Assert.Equal(ComparisonState.Restarted, rows["partial"].State);
        Assert.Equal(ComparisonState.NotRun, rows["gone"].State);
        Assert.Equal(ComparisonState.New, rows["new"].State);
        Assert.False(rows.ContainsKey("unknown"));

        var faster = new ComparisonRow(rows["faster"]);
        Assert.Equal("100", faster.ReadsBefore);
        Assert.Equal("25", faster.ReadsSince);
        Assert.Equal("−75%", faster.ReadsChange);
        Assert.Equal("−60%", faster.TimeChange);
        Assert.Equal("—", new ComparisonRow(rows["new"]).TimeChange);
    }

    [Fact]
    public void Saved_baselines_never_hold_values_and_survive_a_restart()
    {
        var store = new BaselineStore(FilePath);
        store.Save("a:1433", new(SavedAt, [Counter("k", 1, 1, 1, sql: "SELECT 'secret-value'")], [], Masked: false));
        store.Save("b:1433", new(SavedAt, [Counter("k", 1, 1, 1, sql: "SELECT ?")], [], Masked: true));

        Assert.DoesNotContain("secret-value", File.ReadAllText(FilePath));
        var reopened = new BaselineStore(FilePath);
        Assert.Equal("SELECT ?", reopened.Get("a:1433")!.Queries[0].SqlText);
        // Masked text is stored as it is; masking it twice would hide all of it.
        Assert.Equal("SELECT ?", reopened.Get("b:1433")!.Queries[0].SqlText);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
        reopened.Remove("a:1433");
        Assert.Null(new BaselineStore(FilePath).Get("a:1433"));
        Assert.NotNull(new BaselineStore(FilePath).Get("b:1433"));
    }

    [Fact]
    public async Task Save_change_and_compare_through_the_screen()
    {
        var session = new FakeSession { Counters = [Counter("k", 10, 1000, 50_000), Counter("idle", 1, 1, 1)] };
        var vm = new MainWindowViewModel(new FakeFactory(session), NullLogger.Instance, baselineStore: new BaselineStore(FilePath));
        (vm.Connection.Username, vm.Connection.Password, vm.Connection.Database) = ("user", "test-only", "example");
        try
        {
            await vm.Connection.ConnectCommand.ExecuteAsync(null);
            vm.PageIndex = 2;
            vm.Queries.TabIndex = 4;
            Assert.False(vm.Queries.Compare.CompareCommand.CanExecute(null));
            await vm.Queries.Compare.SaveBaselineCommand.ExecuteAsync(null);
            Assert.True(vm.Queries.Compare.HasBaseline);
            Assert.Equal("Replace baseline", vm.Queries.Compare.SaveBaselineLabel);

            session.Counters = [Counter("k", 20, 1200, 60_000), Counter("idle", 1, 1, 1)];
            await vm.Queries.Compare.CompareCommand.ExecuteAsync(null);
            var row = Assert.Single(vm.Queries.Compare.Comparisons);
            Assert.Equal("−80%", row.ReadsChange);
            vm.Queries.Compare.ShowNotRun = true;
            Assert.Equal(2, vm.Queries.Compare.Comparisons.Count);

            vm.Queries.Compare.ClearBaselineCommand.Execute(null);
            Assert.Empty(vm.Queries.Compare.Comparisons);
            Assert.False(vm.Queries.Compare.CompareCommand.CanExecute(null));
        }
        finally { await vm.ShutdownAsync(); }
    }
}
