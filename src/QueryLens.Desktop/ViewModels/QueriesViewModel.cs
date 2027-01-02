using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using QueryLens.Desktop.Services;
using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;
using QueryLens.History;

namespace QueryLens.Desktop.ViewModels;

/// <summary>
/// Queries over a time range, and everything known about each one. The numbers come from the server's
/// plan cache, from what QueryLens recorded, or from Query Store, depending on the range.
/// </summary>
public sealed partial class QueriesViewModel : PageViewModel
{
    public const int QueriesTab = 0, RanTab = 1, WaitsTab = 2, DeadlocksTab = 3, NPlusOneTab = 4, CompareTab = 5;
    private const int EverythingCached = 0, SevenDays = 6, CustomRange = 7;
    private enum Source { Cache, Recorded, QueryStore }

    private IReadOnlyList<QueryListRow> _all = [];
    private HistoryReport? _report;
    // Server waits exist only for the time QueryLens was recording, so the tab says how much of the range that was.
    [ObservableProperty] private string _waitsNote = "";
    private Source _source;
    private string _database = "";
    private DateTimeOffset _loadedAt;
    private int _load;
    private int _detailLoad;
    private DateTimeOffset _evidenceFrom, _evidenceTo;
    private int _evidence;
    private (string Server, string Database, string Hash, int Evidence, int Revision)? _detailKey;
    private (string Server, string Database, string Hash)? _sightingsFor;
    public Task DetailLoad { get; private set; } = Task.CompletedTask;

    [ObservableProperty] private int _tabIndex;
    [ObservableProperty] private int _rangeIndex;
    // The pickers hand over date and time separately, in this computer's time zone.
    [ObservableProperty] private DateTime? _fromDate;
    [ObservableProperty] private TimeSpan? _fromTime;
    [ObservableProperty] private DateTime? _toDate;
    [ObservableProperty] private TimeSpan? _toTime;
    [ObservableProperty] private string _searchText = "";
    public const string AllDatabases = "All databases";
    [ObservableProperty] private IReadOnlyList<string> _databases = [AllDatabases];
    [ObservableProperty] private string? _selectedDatabase = AllDatabases;
    // The list is being replaced, which makes the drop-down report a selection of its own.
    private bool _listingDatabases;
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
    [ObservableProperty] private string _patternSummary = "";
    [ObservableProperty] private string _waitsHeader = "Batch waits & blocking";
    [ObservableProperty] private string _deadlocksHeader = "Deadlocks";
    [ObservableProperty] private string _patternsHeader = "Patterns";

    public QueriesViewModel(Workspace workspace, BaselineStore baselines) : base(workspace)
    {
        Deadlocks = new(workspace) { Range = DeadlockRange };
        Compare = new(workspace, baselines);
        Deadlocks.Loaded += ShowRows;
        NPlusOne = new(workspace) { Range = () => TryRange(out var from, out var to) ? (from, to) : null };
        NPlusOne.Changed += ShowRows;
    }

    public DeadlocksViewModel Deadlocks { get; }
    public NPlusOneViewModel NPlusOne { get; }
    // Reading a query's shape means parsing it, so each text is read once.
    private readonly Dictionary<string, string?> _shapes = [];

    private NPlusOneRow? AsNPlusOne(QueryListRow row)
    {
        if (NPlusOne.All.Count == 0) return null;
        if (!_shapes.TryGetValue(row.Sql, out var key))
            _shapes[row.Sql] = key = NPlusOneDetector.Shape(row.Sql) is { } shape ? NPlusOneDetector.Key(shape) : null;
        return NPlusOne.All.FirstOrDefault(f => f.Source.ChildKey == key && f.Database.Equals(row.Database, StringComparison.OrdinalIgnoreCase));
    }
    public CompareViewModel Compare { get; }
    public string[] Ranges { get; } = ["Everything cached", "Last 15 minutes", "Last hour", "Last 6 hours", "Last 24 hours", "Last 3 days", "Last 7 days", "Custom"];
    /// <summary>The latest read, so callers can wait for it.</summary>
    public Task Load { get; private set; } = Task.CompletedTask;

    public override string Description => TabIndex switch
    {
        DeadlocksTab => "Server-wide · pairs of transactions that blocked each other until SQL Server rolled one back",
        RanTab => "Mostly slow or stuck requests: those still running when QueryLens looks, every 10 seconds",
        NPlusOneTab => "Found by watching calls to the connected database · a list query, then a lookup for each row",
        CompareTab => "Server-wide cached statements · what changed since a saved baseline",
        _ => "What has run · select a query to see everything known about it"
    };
    public override bool IsOnDemand => TabIndex is DeadlocksTab or NPlusOneTab or CompareTab;
    public override bool CanRefresh => TabIndex switch
    {
        DeadlocksTab => Deadlocks.CanRefresh,
        CompareTab => Compare.CanRefresh,
        _ => Workspace.CanRun
    };
    public bool IsCustomRange => RangeIndex == CustomRange;
    public bool HasRange => TabIndex != CompareTab;
    public bool ShowsQueries => !IsOnDemand;
    public bool ShowsSearch => ShowsQueries || TabIndex == NPlusOneTab;
    public bool HasDatabaseFilter => TabIndex is QueriesTab or RanTab or NPlusOneTab;
    public bool HasGaps => GapNotice.Length > 0;
    public bool ShowsGaps => HasGaps && ShowsQueries;
    public bool HasSelected => Selected is not null;
    public bool HasSelectedRequest => SelectedRequest is not null;
    public bool NoRows => Rows.Count == 0 && !Workspace.IsBusy;
    public string EmptyText => _all.Count > 0 ? "No queries match these filters."
        : RangeIndex == EverythingCached ? "No cached queries yet. Run a workload, then refresh."
        : "Nothing recorded in this range. Query totals appear after about a minute of profiling.";

    public bool NoRequests => Requests.Count == 0 && !Workspace.IsBusy;
    public string NoRequestsText => (_report?.Requests.Count ?? 0) > 0 ? "No requests match these filters."
        : "No slow or stuck requests were caught in this time range.\nQuick queries usually finish unseen. They are counted under Queries.";

    public void Connected(string database) => _database = database;

    protected override void Show()
    {
        SearchText = "";
        SelectedDatabase = AllDatabases;
        ShowTab();
    }

    private void ShowTab()
    {
        if (!IsVisible) return;
        if (TabIndex == DeadlocksTab) _ = Deadlocks.RefreshAsync(true);
        else if (TabIndex == CompareTab) Compare.Enter();
        else if (TabIndex == NPlusOneTab) { NPlusOne.Reload(); ShowRows(); }
        else
        {
            NPlusOne.Reload();
            Reload(false);
            _ = Deadlocks.RefreshAsync(false);
        }
    }

    public override Task RefreshAsync(bool force)
    {
        if (TabIndex == DeadlocksTab) return Deadlocks.RefreshAsync(true);
        if (TabIndex == CompareTab) return Compare.RefreshAsync(true);
        NPlusOne.Reload();
        if (TabIndex == NPlusOneTab) return Task.CompletedTask;
        if (force) _ = Deadlocks.RefreshAsync(true);
        // The timer only re-reads the cache, and no faster than it changes.
        else if (RangeIndex != EverythingCached || DateTimeOffset.UtcNow - _loadedAt < TimeSpan.FromSeconds(30)) return Task.CompletedTask;
        Reload(force);
        return Load;
    }

    public override void Tick()
    {
        // A range that ends now keeps moving. Query Store is only read when asked.
        if (TabIndex != CompareTab) NPlusOne.Reload();
        if (IsOnDemand) return;
        if (RangeIndex is > EverythingCached and < SevenDays && _source == Source.Recorded) Reload(false);
        // Waits come from the local recording, so they keep up even when the queries came from Query Store.
        else if (TabIndex == WaitsTab && _source == Source.QueryStore && RangeIndex is > EverythingCached and < SevenDays)
            WaitsLoad = ReloadWaitsAsync();
        // New deadlocks belong in the flags too. This reads at most once a minute.
        _ = Deadlocks.RefreshAsync(false);
    }

    public override void Clear()
    {
        ClearRows();
        Deadlocks.Clear();
        Compare.Clear();
        NPlusOne.Forget();
    }

    public void ClearRows()
    {
        _load++;
        _loadedAt = default;
        _all = []; _report = null; WaitsNote = ""; _shapes.Clear();
        Rows = []; Selected = null; Requests = []; SelectedRequest = null; Waits = [];
        Raise(nameof(NoRequests), nameof(NoRequestsText));
        Notice = GapNotice = "";
    }

    public void Busy()
    {
        Raise(nameof(NoRows), nameof(NoRequests));
    }

    /// <summary>The last hour, on the given tab.</summary>
    public void ShowLastHour(int tab)
    {
        RangeIndex = 2;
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

    public Task WaitsLoad { get; private set; } = Task.CompletedTask;

    private async Task ReloadWaitsAsync()
    {
        if (!IsVisible || Workspace.History is not { } history || _report is null || !TryRange(out var from, out var to)) return;
        var load = _load;
        var server = Workspace.Server;
        var mask = Workspace.Settings.MaskSql;
        try
        {
            var latest = await Task.Run(() => history.Read(server, from, to, mask));
            if (load != _load || _report is null) return;
            _report = _report with { Waits = latest.Waits, CounterCoverage = latest.CounterCoverage };
            WaitsNote = DescribeWaitCoverage(latest, from, to);
            ShowRows();
        }
        catch (Exception e) { Workspace.Logger.LogError(e, "Reading history failed"); }
    }

    private static string DescribeWaitCoverage(HistoryReport? report, DateTimeOffset from, DateTimeOffset to)
    {
        if (report is null) return "";
        var recorded = report.CounterCoverage
            .Select(p => (From: p.From > from ? p.From : from, To: p.To < to ? p.To : to))
            .Where(p => p.To > p.From).ToList();
        if (recorded.Count == 0)
            return "Nothing was recorded in this time range. QueryLens only counts waits while it is open.";
        if (HistoryCoverage.CoversRange(report.CounterCoverage, from, to)) return $"Totals cover {Span(from, to)}.";
        var total = TimeSpan.FromTicks(recorded.Sum(p => (p.To - p.From).Ticks));
        return $"Only {Display.Duration(total.TotalMilliseconds)} of this range were recorded (from {recorded.Min(p => p.From).ToLocalTime():d MMM HH:mm} to {recorded.Max(p => p.To).ToLocalTime():d MMM HH:mm}).";
    }

    private bool TryRange(out DateTimeOffset from, out DateTimeOffset to)
    {
        var now = DateTimeOffset.Now;
        (from, to) = (now - HistoryStore.Retention, now);
        if (IsCustomRange) return TryCombine(out from, out to);
        if (RangeIndex != EverythingCached)
            from = now.AddMinutes(RangeIndex switch { 1 => -15, 2 => -60, 3 => -360, 4 => -1440, 5 => -4320, _ => -10080 });
        return true;
    }

    // Deadlocks come from SQL Server's own files, so "Everything cached" means all that are still there.
    private (DateTime?, DateTime?)? DeadlockRange() => RangeIndex == EverythingCached ? (null, null)
        : !TryRange(out var from, out var to) ? null
        : (from.UtcDateTime, IsCustomRange ? to.UtcDateTime : null);

    private void RangeChanged()
    {
        // What was read for the old range no longer applies.
        Deadlocks.Clear();
        ShowTab();
    }

    private void Reload(bool force)
    {
        if (!IsVisible || IsOnDemand) return;
        var now = DateTimeOffset.Now;
        if (!TryRange(out var from, out var to))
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
                try { report = await Task.Run(() => history.Read(server, from, to, settings.MaskSql), token); }
                catch (Exception e) when (!token.IsCancellationRequested)
                {
                    Workspace.Logger.LogError(e, "Reading history failed");
                    unreadable = true;
                }
            }

            var queryStore = Workspace.Overview?.QueryStoreState is "READ_ONLY" or "READ_WRITE";
            var older = from < now - HistoryStore.Retention - TimeSpan.FromMinutes(1);
            var source = range == EverythingCached ? Source.Cache
                : queryStore && !HistoryCoverage.CoversRange(report?.CounterCoverage ?? [], from, to) ? Source.QueryStore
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
                    notice = "All queries SQL Server still has cached, from every database. Not limited to a time range.";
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
                if (stored.Count == 0) notice = unavailable ? "Query Store could not be read. Showing what QueryLens recorded."
                    : $"Query Store has nothing {Between(from, to)}.";
                else
                {
                    var end = stored[0].CoveredTo < now ? stored[0].CoveredTo : now;
                    notice = $"From Query Store for {_database}, {Between(stored[0].CoveredFrom, end)}.";
                }
            }
            else
            {
                rows = (report?.Queries ?? []).Select(q => QueryListRow.Recorded(new RecordedQueryRow(q))).ToArray();
                Workspace.SampleStatus = "";
                notice = $"Recorded by QueryLens, {Between(from, to)}. Queries using OPTION (RECOMPILE) aren't counted."
                    + (older ? " Only the last 3 days are kept, and Query Store isn't on for this database." : "")
                    + (report?.IsLimited == true ? " Showing the first 500 rows of each list." : "");
            }
            if (load != _load || revision != Workspace.Revision) return;
            _source = source;
            _report = report;
            WaitsNote = DescribeWaitCoverage(report, from, to);
            (_evidenceFrom, _evidenceTo, _evidence) = (from, to, load);
            _all = rows;
            Notice = unreadable ? notice + " The saved history could not be read. Check the local log." : notice;
            GapNotice = source == Source.Cache ? "" :
                (report is null ? "There is no recording for this range." : DescribeGaps(report));
            if (source != Source.Cache && !HistoryCoverage.CoversRange(report?.CounterCoverage ?? [], from, to))
                GapNotice = "QueryLens wasn't recording for all of this time, so totals "
                    + (source == Source.QueryStore ? "for other databases " : "") + "may be too low."
                    + (GapNotice.Length == 0 ? "" : "\n" + GapNotice);
            ShowRows();
        });
    }

    private static string Span(DateTimeOffset from, DateTimeOffset to) => $"{from.ToLocalTime():d MMM HH:mm} to {to.ToLocalTime():d MMM HH:mm}";

    private static string Between(DateTimeOffset from, DateTimeOffset to) => $"between {from.ToLocalTime():d MMM HH:mm} and {to.ToLocalTime():d MMM HH:mm}";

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
            lines.Add("Not recording: " + string.Join(", ", report.Gaps.Take(5).Select(g => Gap(g.From, g.To))) + (report.Gaps.Count > 5 ? ", …" : ""));
        foreach (var u in report.Unrecorded.Take(3))
            lines.Add($"{Gap(u.From, u.To)}: the server ran at least {u.Executions:N0} statements, using {Display.Duration(u.CpuMicroseconds / 1000d)} of CPU.");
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
        var chatty = recorded.Where(IsChatty).Select(q => q.Statement).ToHashSet();
        var chattyKeys = recorded.Where(IsChatty).Select(q => Key(q.DatabaseName, HashOfStatement(q.Statement))).ToHashSet();
        ListDatabases();

        var flagged = _all.Select(r => r with
        {
            IsChatty = r.Statement.Length > 0 ? chatty.Contains(r.Statement) : r.Hash.Length > 0 && chattyKeys.Contains(Key(r.Database, r.Hash)),
            IsNPlusOne = AsNPlusOne(r) is not null,
            HasDeadlock = r.Hash.Length > 0 && Deadlocks.Involving(r.Database, r.Hash).Count > 0
        });
        var shown = flagged.Where(r => (!FlaggedOnly || r.Flag.Length > 0) && InDatabase(r.Database) && Search.Matches(search, r.Hash, r.Sql));
        // Busiest first; clicking a column header sorts by anything else.
        var ranked = shown.OrderByDescending(r => r.CpuMilliseconds).ToArray();
        if (!ranked.SequenceEqual(Rows))
        {
            var selected = Selected;
            Rows = ranked;
            Selected = ranked.FirstOrDefault(r => r.Database == selected?.Database && r.Hash == selected.Hash && r.Sql == selected.Sql);
        }
        ShowDetail();

        var requests = (_report?.Requests ?? [])
            .Where(r => (!BlockedOnly || r.BlockedBy is not null) && InDatabase(r.DatabaseName ?? "Unknown database")
                && Search.Matches(search, r.SessionId.ToString(CultureInfo.InvariantCulture), r.Application, r.Waits, r.SqlText))
            .Select(r => new RequestRow(r, FlagsFor(r, chattyKeys))).ToArray();
        if (!requests.SequenceEqual(Requests))
        {
            var selected = SelectedRequest?.Source;
            Requests = requests;
            SelectedRequest = requests.FirstOrDefault(r => r.Source.SessionId == selected?.SessionId && r.Source.FirstSeen == selected.FirstSeen);
        }

        var waits = (_report?.Waits ?? []).Where(w => Search.Matches(search, w.WaitType)).Select(w => new WaitRow(w.WaitType, w.Milliseconds, w.Tasks)).ToArray();
        if (!waits.SequenceEqual(Waits)) Waits = waits;
        NPlusOne.Show(p => InDatabase(p.Database) && Search.Matches(search, p.Source.ParentSql, p.Source.ChildSql));
        Raise(nameof(NoRows), nameof(EmptyText), nameof(NoRequests), nameof(NoRequestsText));
    }

    private bool InDatabase(string database) => SelectedDatabase is null or AllDatabases
        || database.Equals(SelectedDatabase, StringComparison.OrdinalIgnoreCase);

    private void ListDatabases()
    {
        var chosen = SelectedDatabase ?? AllDatabases;
        var names = _all.Select(r => r.Database)
            .Concat((_report?.Requests ?? []).Select(r => r.DatabaseName ?? "Unknown database"))
            .Concat(NPlusOne.All.Select(p => p.Database))
            // The chosen one stays, even when this range has nothing from it.
            .Concat(chosen == AllDatabases ? [] : [chosen])
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        string[] next = [AllDatabases, .. names];
        if (next.SequenceEqual(Databases)) return;
        _listingDatabases = true;
        Databases = next;
        SelectedDatabase = null;
        SelectedDatabase = chosen;
        _listingDatabases = false;
    }

    private static string[] Hashes(RecordedRequest request) => request.QueryHashes.Split(", ", StringSplitOptions.RemoveEmptyEntries);

    private string FlagsFor(RecordedRequest request, HashSet<(string, string)> chatty)
    {
        var hashes = Hashes(request);
        return string.Join(" · ", new[]
        {
            hashes.Any(h => chatty.Contains(Key(request.DatabaseName, h))) ? "Chatty" : null,
            hashes.Any(h => Deadlocks.Involving(request.DatabaseName ?? "", h).Count > 0) ? "Deadlock" : null
        }.OfType<string>());
    }

    private void ShowDetail()
    {
        var row = Selected;
        if (row is null)
        {
            _detailLoad++; _detailKey = null; _sightingsFor = null;
            Sightings = []; DeadlockText = null;
            SightingSummary = DeadlockSummary = PatternSummary = "";
            (WaitsHeader, DeadlocksHeader, PatternsHeader) = ("Batch waits & blocking", "Deadlocks", "Patterns");
            return;
        }
        var matchable = row.Hash.Length > 0;

        var key = (Workspace.Server, row.Database, row.Hash, _evidence, Workspace.Revision);
        if (_detailKey != key)
        {
            _detailKey = key;
            DetailLoad = LoadSightingsAsync(row, ++_detailLoad);
        }

        var deadlocks = matchable ? Deadlocks.Involving(row.Database, row.Hash) : [];
        DeadlocksHeader = deadlocks.Count > 0 ? $"Deadlocks ({deadlocks.Count})" : "Deadlocks";
        DeadlockSummary = deadlocks.Count > 0
            ? (deadlocks.Count > 5 ? "Showing the 5 newest. " : "") + "A deadlock is linked to a query while its plan is still cached, so older ones may be missing. The Deadlocks tab lists the rest for this time range."
            : "No deadlock is linked to this query. The Deadlocks tab lists those SQL Server recorded in this time range.";
        DeadlockText = deadlocks.Count == 0 ? null
            : string.Join("\n\n\n", deadlocks.Take(5).Select(d => $"-- Deadlock at {d.Time}\n{d.Details}"));

        var traced = AsNPlusOne(row);
        PatternsHeader = traced is not null ? "Patterns (N+1)" : row.IsChatty ? "Patterns (chatty)" : "Patterns";
        var chatty = row.IsChatty ? "Chatty: quick each time but run very often. Check the code for a query inside a loop."
            : "This query was not run often enough to be marked chatty.";
        PatternSummary = traced is null ? chatty
            : $"N+1: a query returned {traced.Rows:N0} rows, then this one ran {traced.Runs:N0} times on the same connection. The query that came first:\n{traced.Source.ParentSql}"
                + (row.IsChatty ? "\n\n" + chatty : "");
    }

    private async Task LoadSightingsAsync(QueryListRow row, int load)
    {
        var shown = (Workspace.Server, row.Database, row.Hash);
        if (_sightingsFor != shown)
        {
            _sightingsFor = shown;
            Sightings = [];
            WaitsHeader = "Batch waits & blocking";
            SightingSummary = "Loading recorded batch context…";
        }
        if (Workspace.History is not { } history || row.Hash.Length == 0)
        {
            SightingSummary = "Local batch evidence is unavailable, or this query has no usable fingerprint.";
            return;
        }
        var revision = Workspace.Revision;
        var server = Workspace.Server;
        var from = _evidenceFrom; var to = _evidenceTo;
        var mask = Workspace.Settings.MaskSql;
        var token = Workspace.Lifetime;
        try
        {
            var evidence = await Task.Run(() => history.ReadSightings(server, row.Database, row.Hash, from, to, mask), token);
            if (token.IsCancellationRequested || load != _detailLoad || revision != Workspace.Revision) return;
            var sightings = evidence.Requests.Select(r => new RequestRow(r)).ToArray();
            if (!sightings.SequenceEqual(Sightings)) Sightings = sightings;
            var blocked = Sightings.Count(s => s.Source.BlockedBy is not null);
            var waited = Sightings.Count(s => s.Source.Waits.Length > 0);
            WaitsHeader = blocked > 0 ? $"Batch waits & blocking ({blocked})" : "Batch waits & blocking";
            SightingSummary = Sightings.Count == 0
                ? "No matching recorded batch in this range. Short runs or recording gaps can hide evidence."
                : $"Batch-level evidence only: {Sightings.Count:N0} matching batches · {waited:N0} had waits · {blocked:N0} had blocking. These waits and blockers may belong to another statement in the same request, not this query. Elapsed time is for the whole request."
                    + (evidence.IsLimited ? " Showing the newest 500 matching batches; more exist." : "");
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception e)
        {
            Workspace.Logger.LogError(e, "Reading query sightings failed");
            if (load == _detailLoad && revision == Workspace.Revision)
                SightingSummary = "Recorded batch evidence could not be read; this does not mean no blocking occurred.";
        }
    }

    partial void OnSelectedChanged(QueryListRow? value)
    {
        Raise(nameof(HasSelected));
        ShowDetail();
    }
    partial void OnSelectedRequestChanged(RequestRow? value) => Raise(nameof(HasSelectedRequest));
    partial void OnGapNoticeChanged(string value) => Raise(nameof(HasGaps), nameof(ShowsGaps));
    partial void OnSearchTextChanged(string value) => ShowRows();
    partial void OnSelectedDatabaseChanged(string? value)
    {
        if (!_listingDatabases) ShowRows();
    }
    partial void OnFlaggedOnlyChanged(bool value) => ShowRows();
    partial void OnBlockedOnlyChanged(bool value) => ShowRows();
    partial void OnFromDateChanged(DateTime? value) => RangeChanged();
    partial void OnFromTimeChanged(TimeSpan? value) => RangeChanged();
    partial void OnToDateChanged(DateTime? value) => RangeChanged();
    partial void OnToTimeChanged(TimeSpan? value) => RangeChanged();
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
        RangeChanged();
    }
    partial void OnTabIndexChanged(int value)
    {
        Workspace.SampleStatus = "";
        Raise(nameof(ShowsSearch), nameof(HasDatabaseFilter), nameof(Description), nameof(IsOnDemand), nameof(CanRefresh), nameof(HasRange), nameof(ShowsQueries), nameof(ShowsGaps));
        ShowTab();
    }
}
