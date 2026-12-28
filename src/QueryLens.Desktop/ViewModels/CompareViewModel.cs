using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using QueryLens.Desktop.Services;

namespace QueryLens.Desktop.ViewModels;

public sealed record ComparisonRow(QueryComparison Source)
{
    public string Key => Source.Key;
    public string Database => Source.DatabaseName ?? "Unknown database";
    public string Preview => Display.Preview(Source.SqlText);
    public string Sql => Source.SqlText ?? "SQL text unavailable";
    public string State => Source.State switch
    {
        ComparisonState.New => "New", ComparisonState.NotRun => "Not run since",
        ComparisonState.Restarted => "Can't compare", _ => "Compared"
    };
    public string RunsBefore => Source.Before?.Runs.ToString("N0") ?? "—";
    public string RunsSince => Source.Since?.Runs.ToString("N0") ?? "—";
    public string ReadsBefore => Source.Before?.ReadsPerRun is { } v ? Display.Count(v) : "—";
    public string ReadsSince => Source.Since?.ReadsPerRun is { } v ? Display.Count(v) : "—";
    public string ReadsChange => Change(Source.Before?.ReadsPerRun, Source.Since?.ReadsPerRun);
    public string TimeBefore => Source.Before?.MillisecondsPerRun is { } v ? Display.Duration(v) : "—";
    public string TimeSince => Source.Since?.MillisecondsPerRun is { } v ? Display.Duration(v) : "—";
    public string TimeChange => Change(Source.Before?.MillisecondsPerRun, Source.Since?.MillisecondsPerRun);

    // Columns show formatted text, so they sort by these instead.
    public long? RunsBeforeValue => Source.Before?.Runs;
    public long? RunsSinceValue => Source.Since?.Runs;
    public double? ReadsBeforeValue => Source.Before?.ReadsPerRun;
    public double? ReadsSinceValue => Source.Since?.ReadsPerRun;
    public double? ReadsChangeValue => Ratio(Source.Before?.ReadsPerRun, Source.Since?.ReadsPerRun);
    public double? TimeBeforeValue => Source.Before?.MillisecondsPerRun;
    public double? TimeSinceValue => Source.Since?.MillisecondsPerRun;
    public double? TimeChangeValue => Ratio(Source.Before?.MillisecondsPerRun, Source.Since?.MillisecondsPerRun);
    private static double? Ratio(double? before, double? since) => before is > 0 ? since / before : null;

    /// <summary>Negative is an improvement: less time or fewer reads for each run.</summary>
    private static string Change(double? before, double? since)
    {
        if (before is not > 0 || since is not { } now) return "—";
        var percent = Math.Round((now - before.Value) / before.Value * 100);
        return percent == 0 ? "same" : $"{(percent > 0 ? "+" : "−")}{Math.Abs(percent):N0}%";
    }
}

/// <summary>The Before / after tab: save what the cache holds now, change something, compare.</summary>
public sealed partial class CompareViewModel(Workspace workspace, BaselineStore baselines) : PageViewModel(workspace)
{
    private IReadOnlyList<ComparisonRow> _all = [];
    [ObservableProperty] private IReadOnlyList<ComparisonRow> _comparisons = [];
    [ObservableProperty] private ComparisonRow? _selectedComparison;
    [ObservableProperty] private bool _showNotRun;
    [ObservableProperty] private string _baselineLabel = "No baseline saved.";
    [ObservableProperty] private string _compareNotice = "";

    public Task CompareLoad { get; private set; } = Task.CompletedTask;
    public bool HasSelectedComparison => SelectedComparison is not null;
    public bool HasBaseline => Workspace.IsConnected && baselines.Get(Workspace.Server) is not null;
    public string SaveBaselineLabel => HasBaseline ? "Replace baseline" : "Save baseline";
    public override bool IsOnDemand => true;
    public override bool CanRefresh => CanCompare();

    partial void OnSelectedComparisonChanged(ComparisonRow? value) => Raise(nameof(HasSelectedComparison));
    partial void OnShowNotRunChanged(bool value) => ShowComparisons();

    protected override void Show() => UpdateBaseline();
    public override Task RefreshAsync(bool force) => CompareAsync();

    private void ShowComparisons()
    {
        var selected = SelectedComparison?.Key;
        Comparisons = _all.Where(r => ShowNotRun || r.Source.State != ComparisonState.NotRun).ToArray();
        SelectedComparison = Comparisons.FirstOrDefault(r => r.Key == selected);
    }

    public override void Clear()
    {
        _all = [];
        ShowComparisons();
        CompareNotice = "";
        UpdateBaseline();
    }

    public void UpdateBaseline()
    {
        var saved = Workspace.IsConnected ? baselines.Get(Workspace.Server) : null;
        BaselineLabel = saved is null ? "No baseline saved."
            : $"Baseline saved {saved.SavedAt.ToLocalTime():d MMM HH:mm:ss} · {saved.Queries.Count:N0} statement{(saved.Queries.Count == 1 ? "" : "s")}.";
        Raise(nameof(HasBaseline), nameof(SaveBaselineLabel));
        SaveBaselineCommand.NotifyCanExecuteChanged();
        CompareCommand.NotifyCanExecuteChanged();
        ClearBaselineCommand.NotifyCanExecuteChanged();
    }

    private bool CanSaveBaseline() => CanClear() && Workspace.CanMonitor;
    private bool CanCompare() => CanSaveBaseline() && HasBaseline;
    private bool CanClear() => Workspace.CanRun && !Workspace.IsBusy;
    private bool CanClearBaseline() => CanClear() && HasBaseline;
    [RelayCommand(CanExecute = nameof(CanSaveBaseline))]
    private Task SaveBaselineAsync() => CompareLoad = Workspace.RunAsync(async (session, token) =>
    {
        var server = Workspace.Server;
        var reading = await session.GetCountersAsync(null, token);
        token.ThrowIfCancellationRequested();
        if (!TryStore(() => baselines.Save(server, reading))) return;
        Clear();
        CompareNotice = "Now make your change, run the queries again, then press Compare.";
    });

    [RelayCommand(CanExecute = nameof(CanCompare))]
    private Task CompareAsync() => CompareLoad = Workspace.RunAsync(async (session, token) =>
    {
        if (baselines.Get(Workspace.Server) is not { } baseline) return;
        var revision = Workspace.Revision;
        var reading = await session.GetCountersAsync(null, token);
        if (revision != Workspace.Revision) return;
        _all = BaselineComparison.Compare(baseline, reading.Queries).Select(r => new ComparisonRow(r)).ToArray();
        ShowComparisons();
        var ran = _all.Count(r => r.Source.Since is not null);
        CompareNotice = $"{ran:N0} statement{(ran == 1 ? "" : "s")} ran since the baseline · compared {DateTime.Now:HH:mm:ss}. A query whose text you changed shows as New.";
    });

    [RelayCommand(CanExecute = nameof(CanClearBaseline))]
    private void ClearBaseline()
    {
        if (!TryStore(() => baselines.Remove(Workspace.Server))) return;
        Clear();
    }

    private bool TryStore(Action change)
    {
        try { change(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Workspace.Logger.LogError(e, "Saving the baseline failed");
            CompareNotice = "The baseline file could not be written.";
            return false;
        }
    }
}
