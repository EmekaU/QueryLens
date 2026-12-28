using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using QueryLens.Data.Models;
using QueryLens.Desktop.Services;
using QueryLens.History;

namespace QueryLens.Desktop.ViewModels;

public sealed record DeadlockRow(Deadlock Source)
{
    private DeadlockProcess? Victim => Source.Processes.FirstOrDefault(p => p.IsVictim) ?? Source.Processes.FirstOrDefault();
    public DateTime When => DateTime.SpecifyKind(Source.OccurredUtc, DateTimeKind.Utc).ToLocalTime();
    public string Time => When.ToString("d MMM HH:mm:ss");
    public string Database => Victim?.DatabaseName ?? "—";
    public string Objects => Join(Source.Resources.Select(r => r.ObjectName));
    public string Sessions => Join(Source.Processes.Select(p => p.IsVictim ? $"{p.SessionId} (victim)" : p.SessionId.ToString()));
    public string Preview => Display.Preview(Victim?.Statement ?? Victim?.SentText);

    private static string Join(IEnumerable<string?> values)
    {
        var text = string.Join(", ", values.Where(v => !string.IsNullOrEmpty(v)).Distinct());
        return text.Length == 0 ? "—" : text;
    }

    // Everything but the SQL is written as comments, so what gets copied stays readable as a script.
    public string Details
    {
        get
        {
            static string Line(string? value) => (value ?? "—").ReplaceLineEndings(" ");
            var text = new StringBuilder();
            foreach (var r in Source.Resources)
            {
                text.Append("-- ").Append(Line(r.ObjectName ?? r.Kind));
                if (r.IndexName is not null) text.Append(" · index ").Append(Line(r.IndexName));
                text.Append(" · held by ").Append(string.Join(", ", r.Holders.Select(l => $"{l.SessionId} ({l.Mode})")))
                    .Append(" · wanted by ").AppendLine(string.Join(", ", r.Waiters.Select(l => $"{l.SessionId} ({l.Mode})")));
            }
            foreach (var p in Source.Processes.OrderByDescending(p => p.IsVictim))
            {
                text.AppendLine().Append("-- SPID ").Append(p.SessionId)
                    .Append(p.IsVictim ? " · rolled back as the victim" : " · carried on")
                    .Append(" · ").Append(Line(p.Application)).Append(" · ").Append(Line(p.LoginName))
                    .Append(" · ").AppendLine(Line(p.IsolationLevel));
                // SQL Server often records no statement, only what the client sent.
                if (p.Statement is { } statement) text.AppendLine(statement);
                if (p.SentText is { } sent && sent != p.Statement) text.AppendLine("-- What the application sent").AppendLine(sent);
                if (p.Statement is null && p.SentText is null) text.AppendLine("-- SQL text unavailable");
            }
            return text.ToString().Trim();
        }
    }
}

/// <summary>Deadlocks SQL Server recorded, each linked to the queries in it where that is known.</summary>
public sealed partial class DeadlocksViewModel(Workspace workspace) : PageViewModel(workspace)
{
    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(60);
    private IReadOnlyList<DeadlockLink> _saved = [];
    private DateTimeOffset _readAt = DateTimeOffset.MinValue;
    private int _load;
    [ObservableProperty] private IReadOnlyList<DeadlockRow> _rows = [];
    [ObservableProperty] private DeadlockRow? _selected;
    [ObservableProperty] private string _notice = "";

    public Task DeadlockLoad { get; private set; } = Task.CompletedTask;
    public bool HasSelected => Selected is not null;
    public override bool IsOnDemand => true;
    /// <summary>The times to show, where null means no bound. Gives nothing while the chosen range isn't usable.</summary>
    public Func<(DateTime? FromUtc, DateTime? ToUtc)?> Range { get; set; } = () => (null, null);
    public override bool CanRefresh => Workspace.CanRun && Workspace.CanMonitor;
    /// <summary>A new read finished.</summary>
    public event Action? Loaded;

    partial void OnSelectedChanged(DeadlockRow? value) => Raise(nameof(HasSelected));

    public override void Clear()
    {
        _load++;
        _readAt = DateTimeOffset.MinValue;
        _saved = [];
        Rows = []; Selected = null; Notice = "";
    }

    public override Task RefreshAsync(bool force)
    {
        if (!Workspace.CanRun) return DeadlockLoad;
        if (!Workspace.CanMonitor)
        {
            Notice = "This login can't view server state, which reading deadlocks needs.";
            return Task.CompletedTask;
        }
        if (!force && DateTimeOffset.UtcNow - _readAt < FreshFor) return DeadlockLoad;
        if (Range() is not { } range)
        {
            Clear();
            Notice = "Pick both dates and times, with From earlier than To.";
            return Task.CompletedTask;
        }
        _readAt = DateTimeOffset.UtcNow;
        var load = ++_load;
        return DeadlockLoad = Workspace.RunAsync(async (session, token) =>
        {
            if (load != _load) return;
            var revision = Workspace.Revision;
            Notice = "Reading what SQL Server recorded…";
            DeadlockList list;
            try { list = await session.GetDeadlocksAsync(token, range.FromUtc, range.ToUtc); }
            catch (Exception) when (!token.IsCancellationRequested && load == _load)
            {
                // Not fresh: the next look tries again.
                _readAt = DateTimeOffset.MinValue;
                Notice = "Deadlocks could not be read.";
                throw;
            }
            if (load != _load) return;
            var server = Workspace.Server;
            var saved = Workspace.History is { } history ? await Task.Run(() =>
            {
                history.AddDeadlockLinks(server, HistoryRecorder.Links(list));
                return history.ReadDeadlockLinks(server);
            }, token) : HistoryRecorder.Links(list);
            token.ThrowIfCancellationRequested();
            if (load != _load || revision != Workspace.Revision) return;
            _saved = saved;
            var selected = Selected?.Source.OccurredUtc;
            Rows = list.Items.Select(d => new DeadlockRow(d)).ToArray();
            Selected = Rows.FirstOrDefault(d => d.Source.OccurredUtc == selected);
            var found = Rows.Count == 0 ? "SQL Server's system_health files have no deadlocks in this time range."
                : $"{Rows.Count} most recent, newest first · read {DateTime.Now:HH:mm:ss} from SQL Server's system_health session. Old ones drop off as its files roll over.";
            Notice = list.Unreadable == 0 ? found : $"{found} {list.Unreadable} could not be read.";
            Loaded?.Invoke();
        });
    }

    /// <summary>The deadlocks a query was in, newest first.</summary>
    public IReadOnlyList<DeadlockRow> Involving(string database, string hash)
    {
        bool Same(string? db, string other) => other.Equals(hash, StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrEmpty(db) || db.Equals(database, StringComparison.OrdinalIgnoreCase));
        if (Range() is not { } range) return [];
        return Rows.Where(r => !(r.Source.OccurredUtc < range.FromUtc) && !(r.Source.OccurredUtc > range.ToUtc))
            .Where(r => r.Source.Processes.Any(p => p.QueryHashes.Any(h => Same(p.DatabaseName, h)))
                // Kept from an earlier look, for plans that have since left the cache.
                || _saved.Any(l => Math.Abs((l.OccurredUtc - DateTime.SpecifyKind(r.Source.OccurredUtc, DateTimeKind.Utc)).TotalMilliseconds) < 1
                    && Same(l.DatabaseName, l.QueryHash)))
            .ToArray();
    }
}
