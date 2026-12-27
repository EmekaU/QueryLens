using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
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
public partial class MainWindowViewModel
{
    private const double ChartHeight = 56;
    private int _overviewLoad;
    [ObservableProperty] private IReadOnlyList<AttentionRow> _attention = [];
    [ObservableProperty] private IReadOnlyList<TimelineBar> _timeline = [];
    [ObservableProperty] private IReadOnlyList<RankedLine> _busiestQueries = [];
    [ObservableProperty] private IReadOnlyList<RankedLine> _topWaits = [];
    [ObservableProperty] private bool _hasBlocking;
    public Task OverviewLoad { get; private set; } = Task.CompletedTask;

    public int[] BlockedChoices => Services.AppSettings.BlockedChoices;
    public int[] TransactionChoices => Services.AppSettings.TransactionChoices;
    public int[] RunningChoices => Services.AppSettings.RunningChoices;
    public int BlockedSeconds { get => _settings.Current.BlockedSeconds; set => ChangeSettings(_settings.Current with { BlockedSeconds = value }); }
    public int TransactionMinutes { get => _settings.Current.TransactionMinutes; set => ChangeSettings(_settings.Current with { TransactionMinutes = value }); }
    public int RunningSeconds { get => _settings.Current.RunningSeconds; set => ChangeSettings(_settings.Current with { RunningSeconds = value }); }

    public bool HasNoAttention => Attention.Count == 0;
    public bool IsCalm => !HasBlocking;
    partial void OnAttentionChanged(IReadOnlyList<AttentionRow> value) => OnPropertyChanged(nameof(HasNoAttention));
    partial void OnHasBlockingChanged(bool value) => OnPropertyChanged(nameof(IsCalm));

    private void BuildAttention()
    {
        if (_live is null) return;
        var rows = new List<AttentionRow>();
        var blocked = _live.Sessions.Where(s => s.BlockingSessionId is not (null or 0)).OrderByDescending(s => s.WaitMilliseconds ?? 0).ToList();
        HasBlocking = blocked.Count > 0;
        if (HasBlocking)
        {
            var longest = blocked[0];
            Headline = $"{blocked.Count} session{(blocked.Count == 1 ? " is" : "s are")} blocked · longest wait {Display.Duration(longest.WaitMilliseconds ?? 0)} · held by SPID {longest.BlockingSessionId}";
        }

        foreach (var s in blocked.Where(s => (s.WaitMilliseconds ?? 0) >= BlockedSeconds * 1000L))
            rows.Add(new($"Blocked {Display.Duration(s.WaitMilliseconds ?? 0)}", $"SPID {s.SessionId} · by {s.BlockingSessionId} · {Display.Preview(s.SentText ?? s.SqlText)}", s.SessionId, true));
        foreach (var t in (_live.Transactions ?? []).Where(t => t.AgeSeconds >= TransactionMinutes * 60L))
            rows.Add(new($"Open {Age(t.AgeSeconds)}", $"SPID {t.SessionId} · {t.SessionStatus} with a transaction open · {Display.Preview(t.SqlText)}", t.SessionId, false));
        foreach (var s in _live.Sessions.Where(s => s.ElapsedMilliseconds >= RunningSeconds * 1000L && s.BlockingSessionId is null or 0))
            rows.Add(new($"Running {Age(s.ElapsedMilliseconds!.Value / 1000)}", $"SPID {s.SessionId} · {Display.Preview(s.SentText ?? s.SqlText)}", s.SessionId, false));
        Attention = rows.Take(8).ToArray();
    }

    private static string Age(long seconds) => seconds < 60 ? $"{seconds} s" : seconds < 3600 ? $"{seconds / 60} min" : $"{seconds / 3600} h";

    private void ClearOverview()
    {
        _overviewLoad++;
        Attention = []; Timeline = []; BusiestQueries = []; TopWaits = []; HasBlocking = false;
    }

    private void ShowOverviewHistory()
    {
        if (PageIndex == 0 && IsConnected && !IsDisconnecting && !_closing) OverviewLoad = LoadOverviewHistoryAsync();
    }

    private async Task LoadOverviewHistoryAsync()
    {
        if (historyStore is null) return;
        var load = ++_overviewLoad;
        var server = _server;
        var mask = MaskSql;
        var to = DateTimeOffset.Now;
        var from = to.AddHours(-1);
        try
        {
            var report = await Task.Run(() => historyStore.Read(server, from, to, mask));
            if (load != _overviewLoad || !IsConnected) return;
            Timeline = Bars(report, from);
            BusiestQueries = report.Queries.Take(5).Select(q => new RankedLine(Display.Preview(q.SqlText), Display.Duration(q.CpuMicroseconds / 1000d))).ToArray();
            TopWaits = report.Waits.Take(5).Select(w => new RankedLine(w.WaitType, Display.Duration(w.Milliseconds), WaitHelp.Describe(w.WaitType))).ToArray();
        }
        catch (Exception e) { logger.LogError(e, "Reading history failed"); }
    }

    private static TimelineBar[] Bars(HistoryReport report, DateTimeOffset from)
    {
        var buckets = Enumerable.Range(0, 30).Select(i =>
        {
            var start = from.AddMinutes(i * 2);
            var end = start.AddMinutes(2);
            var seen = report.Requests.Where(r => r.FirstSeen < end && r.LastSeen >= start).ToList();
            var recorded = report.Recorded.Any(p => p.From < end && p.To >= start);
            return (start, end, total: seen.Count, blocked: seen.Count(r => r.BlockedBy is not null), recorded);
        }).ToList();
        var peak = Math.Max(1, buckets.Max(b => b.total));
        return buckets.Select(b => new TimelineBar(b.start, b.end,
            (b.total - b.blocked) * ChartHeight / peak, b.blocked * ChartHeight / peak, b.recorded,
            b.recorded ? $"{b.start.ToLocalTime():HH:mm} – {b.end.ToLocalTime():HH:mm}: {b.total} requests seen, {b.blocked} blocked"
                : $"{b.start.ToLocalTime():HH:mm} – {b.end.ToLocalTime():HH:mm}: was not profiling")).ToArray();
    }

    // Opening a bar shows exactly its two minutes.
    [RelayCommand]
    private void OpenTimeline(TimelineBar bar)
    {
        var from = bar.From.LocalDateTime;
        var to = bar.To.LocalDateTime.AddMinutes(1);
        RecordedRangeIndex = 5;
        (RecordedFromDate, RecordedFromTime) = (from.Date, new TimeSpan(from.Hour, from.Minute, 0));
        (RecordedToDate, RecordedToTime) = (to.Date, new TimeSpan(to.Hour, to.Minute, 0));
        RecordedTabIndex = 0;
        PageIndex = 1;
    }

    [RelayCommand]
    private void OpenAttention(AttentionRow row)
    {
        RecordedRangeIndex = 0;
        AttentionOnly = false;
        PageIndex = 1;
        SearchText = "";
        SelectedSession = Sessions.FirstOrDefault(s => s.Id == row.SessionId);
    }

    [RelayCommand]
    private void OpenTopQueries() => OpenLastHour(1);

    [RelayCommand]
    private void OpenTopWaits() => OpenLastHour(2);

    private void OpenLastHour(int tab)
    {
        RecordedRangeIndex = 2;
        RecordedTabIndex = tab;
        PageIndex = 1;
    }
}
