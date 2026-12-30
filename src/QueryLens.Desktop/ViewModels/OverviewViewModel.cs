using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using QueryLens.Desktop.Services;
using QueryLens.Data.Models;
using QueryLens.History;

namespace QueryLens.Desktop.ViewModels;

/// <summary>Something on the server worth looking at now.</summary>
public sealed record AttentionRow(string Problem, string Detail, int SessionId, bool IsBlocked);

/// <summary>Two minutes of the last hour. Heights are in pixels.</summary>
public sealed record TimelineBar(DateTimeOffset From, DateTimeOffset To, double ActiveHeight, double BlockedHeight,
    bool IsRecorded, string Tip)
{
    public bool IsGap => !IsRecorded;
}

public sealed record RankedLine(string Text, string Value, string? Help = null);

/// <summary>The Overview page: what is wrong now, and what the last hour looked like.</summary>
public sealed partial class OverviewViewModel : PageViewModel
{
    private const double ChartHeight = 56;
    private int _load;
    [ObservableProperty] private IReadOnlyList<AttentionRow> _attention = [];
    [ObservableProperty] private IReadOnlyList<TimelineBar> _timeline = [];
    [ObservableProperty] private IReadOnlyList<RankedLine> _busiestQueries = [];
    [ObservableProperty] private IReadOnlyList<RankedLine> _topWaits = [];
    [ObservableProperty] private bool _hasBlocking;
    [ObservableProperty] private string _noAttentionText = "";
    [ObservableProperty] private string _headline = "Waiting for the first sample";
    [ObservableProperty] private string _activeCount = "—";
    [ObservableProperty] private string _blockedCount = "—";
    [ObservableProperty] private string _grantWaitCount = "—";
    [ObservableProperty] private string _transactionCount = "—";
    [ObservableProperty] private string _limitNotice = "";
    [ObservableProperty] private string _serverLabel = "";
    [ObservableProperty] private string _hardwareLabel = "";
    [ObservableProperty] private string _queryStoreLabel = "Not checked";

    public OverviewViewModel(Workspace workspace) : base(workspace) => workspace.LiveArrived += Apply;

    /// <summary>Where the rows on this page lead.</summary>
    public Action<int>? OpenSession { get; set; }
    public Action<int>? OpenQueries { get; set; }
    public Action<DateTime, DateTime>? OpenPeriod { get; set; }
    public Task OverviewLoad { get; private set; } = Task.CompletedTask;

    public override string Description => "Server-wide signals · observations, not an automatic diagnosis";
    public override bool CanRefresh => Workspace.CanRun && Workspace.CanMonitor;
    public override Task RefreshAsync(bool force) => Workspace.RefreshLiveAsync(force);
    public bool HasNoAttention => Attention.Count == 0;
    public bool IsCalm => !HasBlocking;
    public bool HasLimit => LimitNotice.Length > 0;
    partial void OnAttentionChanged(IReadOnlyList<AttentionRow> value) => Raise(nameof(HasNoAttention));
    partial void OnHasBlockingChanged(bool value) => Raise(nameof(IsCalm));
    partial void OnLimitNoticeChanged(string value) => Raise(nameof(HasLimit));

    public void Describe(ConnectionOverview overview)
    {
        ServerLabel = $"SQL Server {overview.Server.Version} · {overview.Server.Edition}";
        HardwareLabel = overview.Hardware is { } h
            ? $"{h.LogicalCpus} visible logical CPUs · {Display.Bytes(h.PhysicalMemoryBytes)} visible RAM · uptime at connection: {Display.Uptime(overview.Uptime)}. VM/container limits can differ."
            : "Hardware visibility is unavailable for this login.";
        QueryStoreLabel = overview.QueryStoreState;
        if (!overview.CanMonitor) Headline = "Monitoring access is limited";
    }

    protected override void Show()
    {
        _ = RefreshAsync(false);
        LoadHistory();
    }

    public override void Tick() => LoadHistory();

    public override void Clear()
    {
        ClearHistory();
        Attention = []; HasBlocking = false; LimitNotice = "";
        ActiveCount = BlockedCount = GrantWaitCount = TransactionCount = "—";
        Headline = "Waiting for the first sample";
    }

    public void ClearHistory()
    {
        _load++;
        Timeline = []; BusiestQueries = []; TopWaits = [];
    }

    private void Apply(LiveSnapshot snapshot)
    {
        var rows = snapshot.Sessions;
        var active = rows.Where(s => s.StartTime.HasValue).Select(s => s.SessionId).Distinct().Count();
        var grantWaiters = snapshot.Grants.Count(g => g.GrantedBytes is null && g.WaitMilliseconds is not null);
        ActiveCount = active.ToString("N0");
        BlockedCount = rows.Count(s => s.Reason == SlowReason.Lock).ToString("N0");
        GrantWaitCount = grantWaiters.ToString("N0");
        TransactionCount = rows.Where(s => s.OpenTransactionCount > 0).Select(s => s.SessionId).Distinct().Count().ToString("N0");
        LimitNotice = snapshot.IsLimited ? $"Capture capped at {Workspace.Settings.ActivityRows:N0} activity rows or grants. Counts describe the captured subset, not server totals." : "";
        Headline = grantWaiters > 0 ? "Requests are waiting for memory" : active > 0 ? "Nothing is blocked" : "Nothing is blocked · no requests running";
        BuildAttention();
    }

    public void BuildAttention()
    {
        if (Workspace.Live is not { } live) return;
        var limits = Workspace.Settings;
        var rows = new List<AttentionRow>();
        var blocked = live.Sessions.Where(s => s.BlockingSessionId is not (null or 0)).OrderByDescending(s => s.WaitMilliseconds ?? 0).ToList();
        HasBlocking = blocked.Count > 0;
        if (HasBlocking)
        {
            var longest = blocked[0];
            Headline = $"{blocked.Count} session{(blocked.Count == 1 ? " is" : "s are")} blocked · longest wait {Display.Duration(longest.WaitMilliseconds ?? 0)} · held by SPID {longest.BlockingSessionId}";
        }

        foreach (var s in blocked.Where(s => (s.WaitMilliseconds ?? 0) >= limits.BlockedSeconds * 1000L))
            rows.Add(new($"Blocked {Display.Duration(s.WaitMilliseconds ?? 0)}", $"SPID {s.SessionId} · by {s.BlockingSessionId} · {Display.Preview(s.SentText ?? s.SqlText)}", s.SessionId, true));
        foreach (var t in (live.Transactions ?? []).Where(t => t.AgeSeconds >= limits.TransactionMinutes * 60L))
            rows.Add(new($"Open {Age(t.AgeSeconds)}", $"SPID {t.SessionId} · {t.SessionStatus} with a transaction open · {Display.Preview(t.SqlText)}", t.SessionId, false));
        foreach (var s in live.Sessions.Where(s => s.ElapsedMilliseconds >= limits.RunningSeconds * 1000L && s.BlockingSessionId is null or 0))
            rows.Add(new($"Running {Age(s.ElapsedMilliseconds!.Value / 1000)}", $"SPID {s.SessionId} · {Display.Preview(s.SentText ?? s.SqlText)}", s.SessionId, false));
        // Blocking shorter than the limit still shows in the headline, so don't call that "nothing".
        NoAttentionText = HasBlocking
            ? $"Blocking observed, but not yet past your {limits.BlockedSeconds}-second limit."
            : "Nothing is over your limits right now.";
        Attention = rows.Take(8).ToArray();
    }

    private static string Age(long seconds) => seconds < 60 ? $"{seconds} s" : seconds < 3600 ? $"{seconds / 60} min" : $"{seconds / 3600} h";

    private void LoadHistory()
    {
        if (IsVisible) OverviewLoad = LoadHistoryAsync();
    }

    private async Task LoadHistoryAsync()
    {
        if (Workspace.History is not { } history) return;
        var load = ++_load;
        var server = Workspace.Server;
        var mask = Workspace.Settings.MaskSql;
        var to = DateTimeOffset.Now;
        var from = to.AddHours(-1);
        try
        {
            var (report, buckets) = await Task.Run(() =>
                (history.Read(server, from, to, mask), history.ReadTimeline(server, from)));
            if (load != _load || !Workspace.IsConnected) return;
            Timeline = Bars(buckets);
            BusiestQueries = report.Queries.Take(5).Select(q => new RankedLine(Display.Preview(q.SqlText), Display.Duration(q.CpuMicroseconds / 1000d))).ToArray();
            TopWaits = report.Waits.Take(5).Select(w => new RankedLine(w.WaitType, Display.Duration(w.Milliseconds), WaitHelp.Describe(w.WaitType))).ToArray();
        }
        catch (Exception e) { Workspace.Logger.LogError(e, "Reading history failed"); }
    }

    private static TimelineBar[] Bars(IReadOnlyList<TimelineBucket> buckets)
    {
        var peak = Math.Max(1, buckets.Max(b => b.Requests));
        return buckets.Select(b => new TimelineBar(b.From, b.To,
            (b.Requests - b.Blocked) * ChartHeight / peak, b.Blocked * ChartHeight / peak, b.IsRecorded,
            b.IsRecorded ? $"{b.From.ToLocalTime():HH:mm} – {b.To.ToLocalTime():HH:mm}: {b.Requests} requests seen, {b.Blocked} blocked"
                : $"{b.From.ToLocalTime():HH:mm} – {b.To.ToLocalTime():HH:mm}: was not profiling")).ToArray();
    }

    // Opening a bar shows exactly its two minutes.
    [RelayCommand]
    private void OpenTimeline(TimelineBar bar) => OpenPeriod?.Invoke(bar.From.LocalDateTime, bar.To.LocalDateTime.AddMinutes(1));

    [RelayCommand]
    private void OpenAttention(AttentionRow row) => OpenSession?.Invoke(row.SessionId);

    [RelayCommand]
    private void OpenTopQueries() => OpenQueries?.Invoke(QueriesViewModel.QueriesTab);

    [RelayCommand]
    private void OpenTopWaits() => OpenQueries?.Invoke(QueriesViewModel.WaitsTab);
}
