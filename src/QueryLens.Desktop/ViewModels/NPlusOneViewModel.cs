using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using QueryLens.Data.Diagnostics;
using QueryLens.Data.Models;
using QueryLens.Desktop.Services;
using QueryLens.History;

namespace QueryLens.Desktop.ViewModels;

public sealed record NPlusOneRow(RecordedPattern Source)
{
    public string Database => Source.Database;
    public long Times => Source.Times;
    public long Rows => Source.Rows;
    public int Runs => Source.Runs;
    public DateTimeOffset SeenValue => Source.LastSeen;
    public string Seen => $"{Source.LastSeen.ToLocalTime():d MMM HH:mm}";
    public string Preview => Display.Preview(Source.ChildSql);
    public string Sql => $"-- The list\n{Source.ParentSql}\n\n-- Run again for each row\n{Source.ChildSql}";
}

/// <summary>
/// N+1 detection. While the setting is on and a server is connected, it traces the calls to the
/// connected database. Only the patterns found are kept; the calls are dropped once checked.
/// </summary>
public sealed partial class NPlusOneViewModel(Workspace workspace) : ObservableObject
{
    // Used when history recording is off, so findings last only as long as the connection.
    private readonly List<(NPlusOneMatch Match, string Database)> _unsaved = [];
    private const int MaximumUnsaved = 5000;
    private NPlusOneStream _stream = new();
    private CancellationTokenSource? _stop;
    private Task _run = Task.CompletedTask;
    private HashSet<long> _read = [];
    private long _processed, _checked;
    private string _database = "";

    [ObservableProperty] private bool _isTracing;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private IReadOnlyList<NPlusOneRow> _rows = [];
    [ObservableProperty] private NPlusOneRow? _selected;

    /// <summary>Everything found in the time range, before the screen's filters.</summary>
    public IReadOnlyList<NPlusOneRow> All { get; private set; } = [];
    public bool HasSelected => Selected is not null;
    public TimeSpan ReadEvery { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan RetryAfter { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>The time range to show; null when it can't be read.</summary>
    public Func<(DateTimeOffset From, DateTimeOffset To)?> Range { get; set; } =
        () => (DateTimeOffset.Now - HistoryStore.Retention, DateTimeOffset.Now);
    /// <summary>What was found changed, so the list and the flags are out of date.</summary>
    public event Action? Changed;

    public void Connected(string database)
    {
        _database = database;
        Sync();
    }

    /// <summary>Starts or stops tracing to match the setting and the connection.</summary>
    public void Sync()
    {
        var wanted = workspace.Settings.DetectNPlusOne && workspace.CanRun && workspace.Connection is not null;
        var running = _stop is { IsCancellationRequested: false };
        if (wanted && !running)
        {
            _stop = CancellationTokenSource.CreateLinkedTokenSource(workspace.Lifetime);
            _run = RunAsync(_run, workspace.Connection!.Session, workspace.Server, _database, _stop.Token);
        }
        else if (!wanted)
        {
            if (running) _stop!.Cancel();
            Status = workspace.Settings.DetectNPlusOne ? "Detection starts when you connect."
                : "N+1 detection is off. Turn it on in Settings to watch for new ones.";
        }
    }

    public Task StopAsync()
    {
        _stop?.Cancel();
        return _run;
    }

    private async Task RunAsync(Task previous, IDiagnosticsSession session, string server, string database, CancellationToken stop)
    {
        // A trace being removed must be gone before another is made.
        await previous;
        var started = false;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var wait = RetryAfter;
                try
                {
                    if (!session.IsConnected) wait = ReadEvery;
                    else if (!await session.CanTraceAsync(stop))
                    {
                        Status = "This login can't detect N+1. It needs ALTER ANY EVENT SESSION and VIEW SERVER STATE. Azure SQL Database isn't supported.";
                        return;
                    }
                    else
                    {
                        // Set first: a start that fails partway can still leave the session on the server.
                        started = true;
                        await session.StartTraceAsync(stop);
                        await WatchAsync(session, server, database, stop);
                        wait = ReadEvery;
                    }
                }
                catch (Exception) when (stop.IsCancellationRequested) { break; }
                catch (Exception e)
                {
                    workspace.Logger.LogError(e, "N+1 detection failed");
                    Status = "N+1 detection stopped and will try again. " + UserError.Describe(e);
                }
                IsTracing = false;
                try { await Task.Delay(wait, stop); }
                catch (OperationCanceledException) { }
            }
        }
        finally
        {
            if (started) await RemoveAsync(session, server, database);
            IsTracing = false;
        }
    }

    // Returns when the trace is no longer on the server.
    private async Task WatchAsync(IDiagnosticsSession session, string server, string database, CancellationToken stop)
    {
        IsTracing = true;
        // A new trace numbers its events afresh, so anything left from an earlier one is finished first.
        Keep(server, database, _stream.Finish());
        _processed = _checked = 0;
        _read = [];
        var since = DateTimeOffset.Now;
        var missed = false;
        while (true)
        {
            await Task.Delay(ReadEvery, stop);
            if (await session.ReadTraceAsync(stop) is not { } batch) return;
            missed |= batch.Processed - _processed > batch.Held;
            _processed = batch.Processed;
            Keep(server, database, _stream.Add(Unread(batch), DateTimeOffset.Now));
            Status = $"Watching calls to {database} since {since:HH:mm} · {_checked:N0} checked"
                + (missed ? " · some were too quick to keep, so patterns may be missing" : "");
        }
    }

    // The trace hands back what it still holds, so calls from the last reading come round again.
    private TracedCall[] Unread(TraceBatch batch)
    {
        var calls = batch.Calls.Where(c => !_read.Contains(c.Sequence)).ToArray();
        _read = batch.Calls.Select(c => c.Sequence).ToHashSet();
        _checked += calls.Length;
        return calls;
    }

    // The session is removed even when tracing was cancelled by disconnecting.
    private async Task RemoveAsync(IDiagnosticsSession session, string server, string database)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (await session.ReadTraceAsync(limit.Token) is { } last) Keep(server, database, _stream.Add(Unread(last), DateTimeOffset.Now));
            await session.StopTraceAsync(limit.Token);
        }
        catch (Exception e)
        {
            workspace.Logger.LogError(e, "Removing the trace failed");
            Status = "The trace could not be removed from the server. Turning detection on again removes it, as does dropping the QueryLens_NPlusOne event session.";
        }
        Keep(server, database, _stream.Finish());
    }

    private void Keep(string server, string database, IReadOnlyList<NPlusOneMatch> matches)
    {
        if (matches.Count == 0) return;
        try
        {
            if (workspace.Settings.RecordHistory && workspace.History is { } history)
                history.AddPatterns(server, database, matches, workspace.Settings.MaskSql);
            else if (_unsaved.Count < MaximumUnsaved)
                _unsaved.AddRange(matches.Select(m => (m, database)));
        }
        catch (Exception e) { workspace.Logger.LogError(e, "Saving N+1 patterns failed"); }
        Reload();
    }

    /// <summary>Reads what was found in the time range.</summary>
    public void Reload()
    {
        var found = new List<RecordedPattern>();
        if (Range() is var (from, to))
        {
            try { found.AddRange(workspace.History?.ReadPatterns(workspace.Server, from, to, workspace.Settings.MaskSql) ?? []); }
            catch (Exception e) { workspace.Logger.LogError(e, "Reading N+1 patterns failed"); }
            found.AddRange(_unsaved.Where(u => u.Match.At >= from.UtcDateTime && u.Match.At <= to.UtcDateTime)
                .Select(u => new RecordedPattern(u.Database, NPlusOneDetector.Key(u.Match.ParentShape), NPlusOneDetector.Key(u.Match.ChildShape),
                    u.Match.ParentSql, u.Match.ChildSql, 1, u.Match.Rows, u.Match.Runs, new(DateTime.SpecifyKind(u.Match.At, DateTimeKind.Utc)))));
        }
        var next = found.GroupBy(p => (p.Database, p.ParentKey, p.ChildKey))
            .Select(g => g.MaxBy(p => p.Runs)! with { Times = g.Sum(p => p.Times), LastSeen = g.Max(p => p.LastSeen) })
            .OrderByDescending(p => p.Times * p.Runs).Select(p => new NPlusOneRow(p)).ToArray();
        if (next.SequenceEqual(All)) return;
        All = next;
        Changed?.Invoke();
    }

    /// <summary>Shows the patterns that pass the screen's filters.</summary>
    public void Show(Func<NPlusOneRow, bool> shown)
    {
        var next = All.Where(shown).ToArray();
        if (next.SequenceEqual(Rows)) return;
        var chosen = Selected?.Source;
        Rows = next;
        Selected = next.FirstOrDefault(r => r.Source.ParentKey == chosen?.ParentKey && r.Source.ChildKey == chosen.ChildKey) ?? next.FirstOrDefault();
    }

    /// <summary>Drops what is held here. Saved history is not touched.</summary>
    public void Forget()
    {
        _unsaved.Clear();
        _stream = new();
        All = [];
        Selected = null;
        Rows = [];
        Changed?.Invoke();
    }

    partial void OnSelectedChanged(NPlusOneRow? value) => OnPropertyChanged(nameof(HasSelected));
}
