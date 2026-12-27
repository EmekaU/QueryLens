using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using QueryLens.Desktop.Services;
using QueryLens.History;

namespace QueryLens.Desktop.ViewModels;

/// <summary>Past ranges on the Live activity page. It reads the local file only, never the server.</summary>
public partial class MainWindowViewModel
{
    private HistoryReport? _report;
    private string _server = "";
    public string[] RecordedRanges { get; } = ["Live now", "Last 15 minutes", "Last hour", "Last 6 hours", "Last 24 hours", "Custom"];
    private int _recordedLoad;
    [ObservableProperty] private int _recordedRangeIndex;
    // The pickers hand over date and time separately, in this computer's time zone.
    [ObservableProperty] private DateTime? _recordedFromDate;
    [ObservableProperty] private TimeSpan? _recordedFromTime;
    [ObservableProperty] private DateTime? _recordedToDate;
    [ObservableProperty] private TimeSpan? _recordedToTime;
    [ObservableProperty] private bool _blockedOnly;
    [ObservableProperty] private int _recordedTabIndex;
    [ObservableProperty] private string _recordedNotice = "";
    [ObservableProperty] private string _gapNotice = "";
    [ObservableProperty] private string _lastRecordedLabel = "";
    [ObservableProperty] private IReadOnlyList<RequestRow> _recordedRequests = [];
    [ObservableProperty] private IReadOnlyList<RecordedQueryRow> _recordedQueries = [];
    [ObservableProperty] private IReadOnlyList<WaitRow> _recordedWaits = [];
    [ObservableProperty] private RequestRow? _selectedRequest;
    [ObservableProperty] private RecordedQueryRow? _selectedRecordedQuery;

    public bool IsCustomRecordedRange => RecordedRangeIndex == 5;
    public bool IsPastActivity => RecordedRangeIndex > 0;
    public bool IsLiveActivity => RecordedRangeIndex == 0;
    /// <summary>The latest read of a past range, so callers can wait for it.</summary>
    public Task RecordedLoad { get; private set; } = Task.CompletedTask;
    public bool HasGaps => GapNotice.Length > 0;
    public bool HasSelectedRequest => SelectedRequest is not null;
    public bool HasSelectedRecordedQuery => SelectedRecordedQuery is not null;
    public bool RecordHistory { get => _settings.Current.RecordHistory; set => ChangeSettings(_settings.Current with { RecordHistory = value }); }

    partial void OnGapNoticeChanged(string value) => OnPropertyChanged(nameof(HasGaps));
    partial void OnSelectedRequestChanged(RequestRow? value) => OnPropertyChanged(nameof(HasSelectedRequest));
    partial void OnSelectedRecordedQueryChanged(RecordedQueryRow? value) => OnPropertyChanged(nameof(HasSelectedRecordedQuery));
    partial void OnBlockedOnlyChanged(bool value) => ApplyFilters();
    partial void OnRecordedFromDateChanged(DateTime? value) => ShowPastActivity();
    partial void OnRecordedFromTimeChanged(TimeSpan? value) => ShowPastActivity();
    partial void OnRecordedToDateChanged(DateTime? value) => ShowPastActivity();
    partial void OnRecordedToTimeChanged(TimeSpan? value) => ShowPastActivity();
    partial void OnHostChanged(string value) => UpdateLastRecorded();
    partial void OnPortChanged(string value) => UpdateLastRecorded();
    partial void OnRecordedRangeIndexChanged(int value)
    {
        if (IsCustomRecordedRange && RecordedFromDate is null)
            (RecordedFromDate, RecordedFromTime, RecordedToDate, RecordedToTime) = LastHour();
        foreach (var name in new[] { nameof(IsCustomRecordedRange), nameof(IsPastActivity), nameof(IsLiveActivity), nameof(PageDescription) })
            OnPropertyChanged(name);
        ClearRecorded();
        ShowPastActivity();
    }

    private static string ServerKey(string host, string port) => $"{host.Trim().ToLowerInvariant()}:{port.Trim()}";

    public void UpdateLastRecorded()
    {
        if (historyStore is null) return;
        try
        {
            LastRecordedLabel = historyStore.LastRecorded(ServerKey(Host, Port)) is { } at
                ? $"QueryLens last recorded this server at {at.ToLocalTime():d MMM HH:mm}."
                : "No recorded history for this server in the last 24 hours.";
        }
        catch (Exception e) { logger.LogError(e, "Reading history failed"); LastRecordedLabel = ""; }
    }

    private void StartRecording(CancellationToken token)
    {
        _server = ServerKey(Host, Port);
        if (historyStore is null || _connection is null || _overview?.CanMonitor != true) return;
        var recorder = new HistoryRecorder(_connection.Session, historyStore, _server, () => RecordHistory, logger);
        _recordTask = recorder.RunAsync(token);
    }

    private void ClearRecorded()
    {
        _report = null; SelectedRequest = null; SelectedRecordedQuery = null;
        RecordedRequests = []; RecordedQueries = []; RecordedWaits = [];
        GapNotice = ""; RecordedNotice = "";
    }

    private void ShowPastActivity()
    {
        if (PageIndex == 1 && IsPastActivity && IsConnected && !IsDisconnecting) RecordedLoad = LoadRecordedAsync();
    }

    private async Task LoadRecordedAsync()
    {
        if (historyStore is null) return;
        // Only the newest request may show its result.
        var load = ++_recordedLoad;
        DateTimeOffset to = DateTimeOffset.Now, from;
        if (!IsCustomRecordedRange)
            from = to.AddMinutes(RecordedRangeIndex switch { 1 => -15, 3 => -360, 4 => -1440, _ => -60 });
        else if (!TryCombine(RecordedFromDate, RecordedFromTime, RecordedToDate, RecordedToTime, out from, out to))
        {
            ClearRecorded();
            RecordedNotice = "Pick both dates and times, with From earlier than To.";
            return;
        }
        var revision = _settingsRevision;
        var server = _server;
        var mask = MaskSql;
        try
        {
            var report = await Task.Run(() => historyStore.Read(server, from, to, mask));
            if (load != _recordedLoad || revision != _settingsRevision || !IsConnected) return;
            _report = report;
            ShowRecordedRows();
            var covered = TimeSpan.FromTicks(report.Recorded.Sum(p => (p.To - p.From).Ticks));
            RecordedNotice = $"{from.ToLocalTime():d MMM HH:mm} to {to.ToLocalTime():d MMM HH:mm} · profiled for {Display.Duration(covered.TotalMilliseconds)} of {Display.Duration((to - from).TotalMilliseconds)} · query totals are read every minute."
                + (report.IsLimited ? " Showing the first 500 rows of each list." : "");
            GapNotice = DescribeGaps(report);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Reading history failed");
            if (load == _recordedLoad) RecordedNotice = "The saved history could not be read. Check the local log.";
        }
    }

    // Lists are only replaced when their rows differ, so a re-read doesn't jump the scroll position.
    private void ShowRecordedRows()
    {
        var search = SearchText.Trim();
        bool Matches(params string?[] fields) => search.Length == 0 || fields.Any(f => f?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);

        var requests = (_report?.Requests ?? [])
            .Where(r => (!BlockedOnly || r.BlockedBy is not null)
                && Matches(r.SessionId.ToString(CultureInfo.InvariantCulture), r.DatabaseName, r.Application, r.Waits, r.SqlText))
            .Select(r => new RequestRow(r)).ToArray();
        if (!requests.SequenceEqual(RecordedRequests))
        {
            var selected = SelectedRequest?.Source;
            RecordedRequests = requests;
            SelectedRequest = requests.FirstOrDefault(r => r.Source.SessionId == selected?.SessionId && r.Source.FirstSeen == selected.FirstSeen);
        }

        // Totals and waits don't say who was blocked, so only the search applies to them.
        var queries = (_report?.Queries ?? []).Where(q => Matches(q.DatabaseName, q.SqlText)).Select(q => new RecordedQueryRow(q)).ToArray();
        if (!queries.SequenceEqual(RecordedQueries))
        {
            var selected = SelectedRecordedQuery?.Source;
            RecordedQueries = queries;
            SelectedRecordedQuery = queries.FirstOrDefault(q => q.Source.DatabaseName == selected?.DatabaseName && q.Source.SqlText == selected?.SqlText);
        }

        var waits = (_report?.Waits ?? []).Where(w => Matches(w.WaitType)).Select(w => new WaitRow(w.WaitType, w.Milliseconds, w.Tasks)).ToArray();
        if (!waits.SequenceEqual(RecordedWaits)) RecordedWaits = waits;
    }

    private static string DescribeGaps(HistoryReport report)
    {
        static string Span(DateTimeOffset from, DateTimeOffset to) => $"{from.ToLocalTime():d MMM HH:mm} – {to.ToLocalTime():HH:mm}";
        if (report.Gaps.Count == 0 && report.Unrecorded.Count == 0) return "";
        var lines = new List<string>();
        if (report.Gaps.Count > 0)
            lines.Add("Was not profiling: " + string.Join(", ", report.Gaps.Take(5).Select(g => Span(g.From, g.To))) + (report.Gaps.Count > 5 ? ", …" : ""));
        foreach (var u in report.Unrecorded.Take(3))
            lines.Add($"Between {Span(u.From, u.To)} the server ran at least {u.Executions:N0} statements using {Display.Duration(u.CpuMicroseconds / 1000d)} of CPU. When within that time is unknown.");
        return string.Join('\n', lines);
    }

    private void ShowRequests() => RecordedRequests = (_report?.Requests ?? [])
        .Where(r => !BlockedOnly || r.BlockedBy is not null).Select(r => new RequestRow(r)).ToArray();

    [RelayCommand]
    private void DeleteHistory()
    {
        try
        {
            historyStore?.Clear();
            ClearRecorded();
            UpdateLastRecorded();
            ShowPastActivity();
            Notice = "Saved history deleted." + (RecordHistory && IsConnected ? " Recording continues; turn it off to stop." : "");
        }
        catch (Exception e) { logger.LogError(e, "Deleting history failed"); Notice = "The saved history could not be deleted."; }
    }
}
