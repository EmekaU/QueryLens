using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using QueryLens.Desktop.Services;
using QueryLens.Data.Models;
using QueryLens.History;

namespace QueryLens.Desktop.ViewModels;

/// <summary>
/// Queries over a time range, and everything known about each one. The numbers come from the server's
/// plan cache, from what QueryLens recorded, or from Query Store, depending on the range.
/// </summary>
public sealed partial class QueriesViewModel : PageViewModel
{
    public const int QueriesTab = 0, RanTab = 1, WaitsTab = 2, DeadlocksTab = 3, CompareTab = 4;
    private const int EverythingCached = 0, SevenDays = 5, CustomRange = 6;
    private enum Source { Cache, Recorded, QueryStore }

    private IReadOnlyList<QueryListRow> _all = [];
    private HistoryReport? _report;
    private Source _source;
    private string _database = "";
    private DateTimeOffset _loadedAt;
    private int _load;

    [ObservableProperty] private int _tabIndex;
    [ObservableProperty] private int _rangeIndex;
    [ObservableProperty] private int _rankingIndex;
    // The pickers hand over date and time separately, in this computer's time zone.
    [ObservableProperty] private DateTime? _fromDate;
    [ObservableProperty] private TimeSpan? _fromTime;
    [ObservableProperty] private DateTime? _toDate;
    [ObservableProperty] private TimeSpan? _toTime;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _flaggedOnly;
    [ObservableProperty] private bool _blockedOnly;
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private string _gapNotice = "";
    [ObservableProperty] private IReadOnlyList<QueryListRow> _rows = [];
    [ObservableProperty] private QueryListRow? _selected;
    [ObservableProperty] private IReadOnlyList<RequestRow> _requests = [];
    [ObservableProperty] private RequestRow? _selectedRequest;
    [ObservableProperty] private IReadOnlyList<WaitRow> _waits = [];
    // What is known about the selected query.
    [ObservableProperty] private IReadOnlyList<RequestRow> _sightings = [];
    [ObservableProperty] private string _sightingSummary = "";
    [ObservableProperty] private string? _deadlockText;
    [ObservableProperty] private string _deadlockSummary = "";
    [ObservableProperty] private string? _patternText;
    [ObservableProperty] private string _patternSummary = "";
    [ObservableProperty] private string _waitsHeader = "Batch waits & blocking";
    [ObservableProperty] private string _deadlocksHeader = "Deadlocks";
    [ObservableProperty] private string _patternsHeader = "Patterns";

    public QueriesViewModel(Workspace workspace, BaselineStore baselines) : base(workspace)
    {
        Deadlocks = new(workspace);
        Compare = new(workspace, baselines);
        Deadlocks.Loaded += ShowRows;
    }

    public DeadlocksViewModel Deadlocks { get; }
    public CompareViewModel Compare { get; }
    public string[] Ranges { get; } = ["Everything cached", "Last 15 minutes", "Last hour", "Last 6 hours", "Last 24 hours", "Last 7 days", "Custom"];
    public string[] Rankings { get; } = ["Total CPU", "Total elapsed", "Average CPU", "Average elapsed", "Executions", "Page reads", "Memory used"];
    /// <summary>The latest read, so callers can wait for it.</summary>
    public Task Load { get; private set; } = Task.CompletedTask;

    public override string Description => TabIndex switch
    {
        DeadlocksTab => "Server-wide · pairs of transactions that blocked each other until SQL Server rolled one back",
        CompareTab => "Server-wide cached statements · what changed since a saved baseline",
        _ => "What has run · select a query to see everything known about it"
    };
    public override bool IsOnDemand => TabIndex is DeadlocksTab or CompareTab;
    public override bool CanRefresh => TabIndex switch
    {
        DeadlocksTab => Deadlocks.CanRefresh,
        CompareTab => Compare.CanRefresh,
        _ => Workspace.CanRun
    };
    public bool IsCustomRange => RangeIndex == CustomRange;
    public bool HasRange => !IsOnDemand;
    public bool HasGaps => GapNotice.Length > 0;
    public bool HasSelected => Selected is not null;
    public bool HasSelectedRequest => SelectedRequest is not null;
    public bool NoRows => Rows.Count == 0 && !Workspace.IsBusy;
    public string EmptyText => _all.Count > 0 ? "No queries match these filters."
        : RangeIndex == EverythingCached ? "No cached queries yet. Run a workload, then refresh."
        : "Nothing recorded in this range. Query totals appear after about a minute of profiling.";

    public void Connected(string database) => _database = database;

    protected override void Show()
    {
        SearchText = "";
        ShowTab();
    }

    private void ShowTab()
    {
        if (!IsVisible) return;
        if (TabIndex == DeadlocksTab) _ = Deadlocks.RefreshAsync(true);
        else if (TabIndex == CompareTab) Compare.Enter();
        else
        {
            Reload(false);
            _ = Deadlocks.RefreshAsync(false);
        }
    }

    public override Task RefreshAsync(bool force)
    {
        if (TabIndex == DeadlocksTab) return Deadlocks.RefreshAsync(true);
        if (TabIndex == CompareTab) return Compare.RefreshAsync(true);
        if (force) _ = Deadlocks.RefreshAsync(true);
        // The timer only re-reads the cache, and no faster than it changes.
        else if (RangeIndex != EverythingCached || DateTimeOffset.UtcNow - _loadedAt < TimeSpan.FromSeconds(30)) return Task.CompletedTask;
        Reload(force);
        return Load;
    }

    public override void Tick()
    {
        // A range that ends now keeps moving. Query Store is only read when asked.
        if (!IsOnDemand && RangeIndex is > EverythingCached and < SevenDays && _source == Source.Recorded) Reload(false);
    }

    public override void Clear()
    {
        ClearRows();
        Deadlocks.Clear();
        Compare.Clear();
    }

    public void ClearRows()
    {
        _load++;
        _loadedAt = default;
        _all = []; _report = null;
        Rows = []; Selected = null; Requests = []; SelectedRequest = null; Waits = [];
        Notice = GapNotice = "";
    }

    public void Busy()
    {
        Raise(nameof(NoRows));
    }

    /// <summary>The last hour, on the given tab, ranked by CPU.</summary>
    public void ShowLastHour(int tab)
    {
        RangeIndex = 2;
        RankingIndex = 0;
        FlaggedOnly = BlockedOnly = false;
        TabIndex = tab;
    }

    public void ShowPeriod(DateTime from, DateTime to)
    {
        RangeIndex = CustomRange;
        (FromDate, FromTime) = (from.Date, new TimeSpan(from.Hour, from.Minute, 0));
        (ToDate, ToTime) = (to.Date, new TimeSpan(to.Hour, to.Minute, 0));
        FlaggedOnly = BlockedOnly = false;
        TabIndex = RanTab;
    }

    private void Reload(bool force)
    {
        if (!IsVisible || IsOnDemand) return;
        var now = DateTimeOffset.Now;
        DateTimeOffset from, to = now;
        if (RangeIndex == EverythingCached) from = now - HistoryStore.Retention;
        else if (!IsCustomRange)
            from = now.AddMinutes(RangeIndex switch { 1 => -15, 2 => -60, 3 => -360, 4 => -1440, _ => -10080 });
        else if (!TryCombine(out from, out to))
        {
            ClearRows();
            Notice = "Pick both dates and times, with From earlier than To.";
            return;
        }
        var load = ++_load;
        _loadedAt = DateTimeOffset.UtcNow;
        var range = RangeIndex;
        Load = Workspace.RunAsync(async (session, token) =>
        {
            // Only the newest request may show its result.
            if (load != _load) return;
            var revision = Workspace.Revision;
            var settings = Workspace.Settings;
            HistoryReport? report = null;
            var unreadable = false;
            if (Workspace.History is { } history)
            {
                var server = Workspace.Server;
                var limits = new NPlusOneLimits(settings.NPlusOneRuns, settings.NPlusOneReadings);
                try { report = await Task.Run(() => history.Read(server, from, to, settings.MaskSql, limits), token); }
                catch (Exception e) when (!token.IsCancellationRequested)
                {
                    Workspace.Logger.LogError(e, "Reading history failed");
                    unreadable = true;
                }
            }

            var queryStore = Workspace.Overview?.QueryStoreState is "READ_ONLY" or "READ_WRITE";
            var older = from < now - HistoryStore.Retention - TimeSpan.FromMinutes(1);
            var source = range == EverythingCached ? Source.Cache
                : queryStore && !HistoryCoverage.Covers(report?.CounterCoverage ?? [], from, to) ? Source.QueryStore
                : Source.Recorded;

            IReadOnlyList<QueryListRow> rows;
            string notice;
            if (source == Source.Cache)
            {
                if (!Workspace.CanMonitor) { rows = []; notice = "This login can't view server state, which reading cached queries needs."; }
                else
                {
                    var workload = await session.GetWorkloadAsync(force, token);
                    rows = workload.Queries.Select(q => QueryListRow.Cached(new QueryRow(q))).ToArray();
                    notice = "Everything SQL Server still has cached, server-wide. Totals cover surviving plans, not a fixed time. What ran and waits show the last 24 hours of recording.";
                    Workspace.SampleStatus = $"Captured {workload.CapturedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} (local) · 30s cache";
                }
            }
            else if (source == Source.QueryStore)
            {
                IReadOnlyList<QueryHistory> stored;
                var unavailable = false;
                try { stored = await session.GetHistoryAsync(from, to, token); }
                catch (Exception e) when (!token.IsCancellationRequested)
                {
                    Workspace.Logger.LogError(e, "Reading Query Store history failed");
                    stored = [];
                    unavailable = true;
                }
                rows = QueryHistoryMerge.Combine(
                    stored.Select(q => QueryListRow.Stored(new HistoryRow(q), _database)).ToArray(),
                    (report?.Queries ?? []).Select(q => QueryListRow.Recorded(new RecordedQueryRow(q))).ToArray(), _database);
                Workspace.SampleStatus = "";
                if (stored.Count == 0) notice = unavailable ? "Query Store could not be read; showing available local history."
                    : $"Query Store has nothing for {Span(from, to)}.";
                else
                {
                    var end = stored[0].CoveredTo < now ? stored[0].CoveredTo : now;
                    notice = $"From Query Store, {_database} only · covers {Span(stored[0].CoveredFrom, end)} (your time). It counts whole time slots, so this can be wider than your range.";
                }
                notice += " Local-only queries are also shown with partial sampled totals. Matching query totals are not added together. Query Store supplies ranked candidates, not a complete execution log. Request, blocking and pattern evidence still needs local recording.";
                if (stored.Count == 0)
                {
                    notice += " Query Store supplied no query totals; local evidence may be incomplete.";
                }
            }
            else
            {
                rows = (report?.Queries ?? []).Select(q => QueryListRow.Recorded(new RecordedQueryRow(q))).ToArray();
                Workspace.SampleStatus = "";
                var covered = TimeSpan.FromTicks((report?.Recorded ?? []).Sum(p => (p.To - p.From).Ticks));
                notice = $"{Span(from, to)} · recorded by QueryLens, server-wide · profiled for {Display.Duration(covered.TotalMilliseconds)} of {Display.Duration((to - from).TotalMilliseconds)} · query totals are read every minute."
                    + (older ? " Only the last 24 hours are kept, and Query Store isn't on for this database." : "")
                    + (report?.IsLimited == true ? " Showing the first 500 rows of each list." : "");
            }
            if (load != _load || revision != Workspace.Revision) return;
            _source = source;
            _report = report;
            _all = rows;
            Notice = unreadable ? notice + " The saved history could not be read. Check the local log." : notice;
            GapNotice = source == Source.Cache ? "" :
                (report is null ? "No local request, blocking or pattern coverage is available for this range." : DescribeGaps(report));
            if (source != Source.Cache && !HistoryCoverage.Covers(report?.CounterCoverage ?? [], from, to))
                GapNotice += (GapNotice.Length == 0 ? "" : "\n") + "Local counter coverage is incomplete. Query Store can supplement only the connected database; other databases and local-only evidence may have gaps.";
            ShowRows();
        });
    }

    private static string Span(DateTimeOffset from, DateTimeOffset to) => $"{from.ToLocalTime():d MMM HH:mm} to {to.ToLocalTime():d MMM HH:mm}";

    private bool TryCombine(out DateTimeOffset from, out DateTimeOffset to)
    {
        from = to = default;
        if (FromDate is not { } a || FromTime is not { } b || ToDate is not { } c || ToTime is not { } e) return false;
        from = new DateTimeOffset(DateTime.SpecifyKind(a.Date + b, DateTimeKind.Local));
        to = new DateTimeOffset(DateTime.SpecifyKind(c.Date + e, DateTimeKind.Local));
        return from < to;
    }

    private static string DescribeGaps(HistoryReport report)
    {
        static string Gap(DateTimeOffset from, DateTimeOffset to) => $"{from.ToLocalTime():d MMM HH:mm} – {to.ToLocalTime():HH:mm}";
        if (report.Gaps.Count == 0 && report.Unrecorded.Count == 0) return "";
        var lines = new List<string>();
        if (report.Gaps.Count > 0)
            lines.Add("Was not profiling: " + string.Join(", ", report.Gaps.Take(5).Select(g => Gap(g.From, g.To))) + (report.Gaps.Count > 5 ? ", …" : ""));
        foreach (var u in report.Unrecorded.Take(3))
            lines.Add($"Between {Gap(u.From, u.To)} the server ran at least {u.Executions:N0} statements using {Display.Duration(u.CpuMicroseconds / 1000d)} of CPU. When within that time is unknown.");
        return string.Join('\n', lines);
    }

    private static (string, string) Key(string? database, string hash) => ((database ?? "").ToUpperInvariant(), hash.ToUpperInvariant());

    /// <summary>Quick each time, but run so often that the caller is probably asking in a loop.</summary>
    private bool IsChatty(RecordedQuery q) => q.Executions > 0 && q.PeakPerMinute >= Workspace.Settings.ChattyPerMinute
        && (double)q.DurationMicroseconds / q.Executions < Workspace.Settings.ChattyMilliseconds * 1000d;

    private static string HashOfStatement(string statement) => QueryListRow.HashOf(statement[(statement.IndexOf(':') + 1)..]);

    // Lists are only replaced when their rows differ, so a re-read doesn't jump the scroll position.
    private void ShowRows()
    {
        var search = SearchText.Trim();
        var recorded = _report?.Queries ?? [];
        var patterns = _report?.NPlusOnes ?? [];
        var chatty = recorded.Where(IsChatty).Select(q => q.Statement).ToHashSet();
        var repeated = patterns.Select(p => p.ChildStatement).ToHashSet();
        var chattyKeys = recorded.Where(IsChatty).Select(q => Key(q.DatabaseName, HashOfStatement(q.Statement))).ToHashSet();
        var repeatedKeys = patterns.Select(p => Key(p.DatabaseName, HashOfStatement(p.ChildStatement))).ToHashSet();

        var flagged = _all.Select(r => r with
        {
            IsRepeated = r.Statement.Length > 0 ? repeated.Contains(r.Statement) : r.Hash.Length > 0 && repeatedKeys.Contains(Key(r.Database, r.Hash)),
            IsChatty = r.Statement.Length > 0 ? chatty.Contains(r.Statement) : r.Hash.Length > 0 && chattyKeys.Contains(Key(r.Database, r.Hash)),
            HasDeadlock = r.Hash.Length > 0 && Deadlocks.Involving(r.Database, r.Hash).Count > 0
        });
        var shown = flagged.Where(r => (!FlaggedOnly || r.Flag.Length > 0) && Search.Matches(search, r.Database, r.Hash, r.Sql));
        var ranked = (RankingIndex switch
        {
            1 => shown.OrderByDescending(r => r.ElapsedMilliseconds),
            2 => shown.OrderByDescending(r => r.AverageCpu),
            3 => shown.OrderByDescending(r => r.AverageElapsed),
            4 => shown.OrderByDescending(r => r.Calls),
            5 => shown.OrderByDescending(r => r.PageReads),
            6 => shown.OrderByDescending(r => r.MemoryBytes ?? 0),
            _ => shown.OrderByDescending(r => r.CpuMilliseconds)
        }).ToArray();
        if (!ranked.SequenceEqual(Rows))
        {
            var selected = Selected;
            Rows = ranked;
            Selected = ranked.FirstOrDefault(r => r.Database == selected?.Database && r.Hash == selected.Hash && r.Sql == selected.Sql);
        }
        ShowDetail();

        var requests = (_report?.Requests ?? [])
            .Where(r => (!BlockedOnly || r.BlockedBy is not null)
                && Search.Matches(search, r.SessionId.ToString(CultureInfo.InvariantCulture), r.DatabaseName, r.Application, r.Waits, r.SqlText))
            .Select(r => new RequestRow(r, FlagsFor(r, repeatedKeys, chattyKeys))).ToArray();
        if (!requests.SequenceEqual(Requests))
        {
            var selected = SelectedRequest?.Source;
            Requests = requests;
            SelectedRequest = requests.FirstOrDefault(r => r.Source.SessionId == selected?.SessionId && r.Source.FirstSeen == selected.FirstSeen);
        }

        var waits = (_report?.Waits ?? []).Where(w => Search.Matches(search, w.WaitType)).Select(w => new WaitRow(w.WaitType, w.Milliseconds, w.Tasks)).ToArray();
        if (!waits.SequenceEqual(Waits)) Waits = waits;
        Raise(nameof(NoRows), nameof(EmptyText));
    }

    private static string[] Hashes(RecordedRequest request) => request.QueryHashes.Split(", ", StringSplitOptions.RemoveEmptyEntries);

    private string FlagsFor(RecordedRequest request, HashSet<(string, string)> repeated, HashSet<(string, string)> chatty)
    {
        var hashes = Hashes(request);
        return string.Join(" · ", new[]
        {
            hashes.Any(h => repeated.Contains(Key(request.DatabaseName, h))) ? "N+1?" : null,
            hashes.Any(h => chatty.Contains(Key(request.DatabaseName, h))) ? "Chatty" : null,
            hashes.Any(h => Deadlocks.Involving(request.DatabaseName ?? "", h).Count > 0) ? "Deadlock" : null
        }.OfType<string>());
    }

    private void ShowDetail()
    {
        var row = Selected;
        if (row is null)
        {
            Sightings = []; DeadlockText = PatternText = null;
            SightingSummary = DeadlockSummary = PatternSummary = "";
            (WaitsHeader, DeadlocksHeader, PatternsHeader) = ("Batch waits & blocking", "Deadlocks", "Patterns");
            return;
        }
        var matchable = row.Hash.Length > 0;

        var sightings = !matchable ? [] : (_report?.Requests ?? [])
            .Where(r => Hashes(r).Contains(row.Hash, StringComparer.OrdinalIgnoreCase)
                && (r.DatabaseName is null || r.DatabaseName.Equals(row.Database, StringComparison.OrdinalIgnoreCase)))
            .Select(r => new RequestRow(r)).ToArray();
        if (!sightings.SequenceEqual(Sightings)) Sightings = sightings;
        var blocked = sightings.Count(s => s.Source.BlockedBy is not null);
        var waited = sightings.Count(s => s.Source.Waits.Length > 0);
        WaitsHeader = blocked > 0 ? $"Batch waits & blocking ({blocked})" : "Batch waits & blocking";
        SightingSummary = sightings.Length == 0
            ? "No matching recorded batch in this view. Short runs can be missed between samples."
            : $"Batch-level evidence only: {sightings.Length:N0} matching batches · {waited:N0} had waits · {blocked:N0} had blocking. These waits and blockers may belong to another statement in the same request, not this query. Elapsed time is for the whole request.";

        var deadlocks = matchable ? Deadlocks.Involving(row.Database, row.Hash) : [];
        DeadlocksHeader = deadlocks.Count > 0 ? $"Deadlocks ({deadlocks.Count})" : "Deadlocks";
        DeadlockSummary = deadlocks.Count > 0
            ? (deadlocks.Count > 5 ? "Showing the 5 newest. " : "") + "A deadlock is linked to a query while its plan is still cached, so older ones may be missing. All of them are on the Deadlocks tab."
            : "No deadlock is linked to this query. The Deadlocks tab lists every one SQL Server recorded.";
        DeadlockText = deadlocks.Count == 0 ? null
            : string.Join("\n\n\n", deadlocks.Take(5).Select(d => $"-- Deadlock at {d.Time}\n{d.Details}"));

        bool IsThis(string? database, string statement) => row.Statement.Length > 0 ? statement == row.Statement
            : matchable && Key(database, HashOfStatement(statement)) == Key(row.Database, row.Hash);
        var texts = new List<string>();
        var found = new List<string>();
        foreach (var n in (_report?.NPlusOnes ?? []).Where(n => IsThis(n.DatabaseName, n.ChildStatement)))
        {
            found.Add($"Possible N+1: run {n.ChildRuns:N0} times, about once for each row another query returned. Check the code for a query inside a loop.");
            texts.Add(new NPlusOneRow(n).Sql);
        }
        foreach (var n in (_report?.NPlusOnes ?? []).Where(n => IsThis(n.DatabaseName, n.ParentStatement)))
        {
            found.Add($"Possibly starts an N+1: another query ran {n.ChildRuns:N0} times, about once for each row this one returned.");
            texts.Add($"-- The query that then repeats\n{n.ChildSql ?? "-- SQL text unavailable"}");
        }
        if (row.IsChatty) found.Add("Chatty: quick each time but run very often.");
        PatternsHeader = row.IsRepeated ? "Patterns (N+1?)" : row.IsChatty ? "Patterns (chatty)" : "Patterns";
        PatternSummary = found.Count == 0 ? "No N+1 or chatty pattern in what was recorded for this range." : string.Join('\n', found);
        PatternText = texts.Count == 0 ? null : string.Join("\n\n\n", texts);
    }

    partial void OnSelectedChanged(QueryListRow? value)
    {
        Raise(nameof(HasSelected));
        ShowDetail();
    }
    partial void OnSelectedRequestChanged(RequestRow? value) => Raise(nameof(HasSelectedRequest));
    partial void OnGapNoticeChanged(string value) => Raise(nameof(HasGaps));
    partial void OnSearchTextChanged(string value) => ShowRows();
    partial void OnFlaggedOnlyChanged(bool value) => ShowRows();
    partial void OnBlockedOnlyChanged(bool value) => ShowRows();
    partial void OnRankingIndexChanged(int value) => ShowRows();
    partial void OnFromDateChanged(DateTime? value) => Reload(false);
    partial void OnFromTimeChanged(TimeSpan? value) => Reload(false);
    partial void OnToDateChanged(DateTime? value) => Reload(false);
    partial void OnToTimeChanged(TimeSpan? value) => Reload(false);
    partial void OnRangeIndexChanged(int value)
    {
        if (IsCustomRange && FromDate is null)
        {
            var now = DateTime.Now;
            var end = now.Date.AddMinutes(Math.Floor(now.TimeOfDay.TotalMinutes) + 1);
            var start = end.AddHours(-1);
            (FromDate, FromTime, ToDate, ToTime) = (start.Date, start.TimeOfDay, end.Date, end.TimeOfDay);
        }
        Raise(nameof(IsCustomRange));
        ClearRows();
        Reload(false);
    }
    partial void OnTabIndexChanged(int value)
    {
        Workspace.SampleStatus = "";
        Raise(nameof(Description), nameof(IsOnDemand), nameof(CanRefresh), nameof(HasRange));
        ShowTab();
    }
}
