using CommunityToolkit.Mvvm.ComponentModel;
using QueryLens.Desktop.Services;

namespace QueryLens.Desktop.ViewModels;

/// <summary>What is running now. Anything from the past is under Queries.</summary>
public sealed partial class ActivityViewModel : PageViewModel
{
    [ObservableProperty] private IReadOnlyList<SessionRow> _sessions = [];
    [ObservableProperty] private SessionRow? _selectedSession;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _attentionOnly;
    [ObservableProperty] private bool _blockedOnly;
    [ObservableProperty] private string _limitNotice = "";

    public ActivityViewModel(Workspace workspace) : base(workspace) => workspace.LiveArrived += Apply;

    public override string Description => "Live, server-wide · active sessions and idle sessions holding transactions";
    public override bool CanRefresh => Workspace.CanRun && Workspace.CanMonitor;
    public override Task RefreshAsync(bool force) => Workspace.RefreshLiveAsync(force);
    public bool HasSelectedSession => SelectedSession is not null;
    public bool HasLimit => LimitNotice.Length > 0;
    public bool NoSessions => Sessions.Count == 0 && !Workspace.IsBusy;
    public string FilterSummary => $"{Sessions.Count:N0} of {Workspace.Live?.Sessions.Count ?? 0:N0} captured rows · filters run locally";
    public string EmptyText => Workspace.Live is null ? "No activity sample yet. Check connection status and monitoring access above."
        : Workspace.Live.Sessions.Count > 0 ? "No captured sessions match these filters."
        : "Nothing is running right now. Short requests can finish between samples.";

    protected override void Show()
    {
        SearchText = "";
        _ = RefreshAsync(false);
    }

    public override void Clear()
    {
        Sessions = []; SelectedSession = null; LimitNotice = "";
    }

    public void Busy() => Raise(nameof(NoSessions));

    /// <summary>Shows one session, with no filter hiding it.</summary>
    public void Select(int sessionId)
    {
        AttentionOnly = BlockedOnly = false;
        SearchText = "";
        SelectedSession = Sessions.FirstOrDefault(s => s.Id == sessionId);
    }

    private void Apply(LiveSnapshot snapshot)
    {
        LimitNotice = snapshot.IsLimited ? $"Capture capped at {Workspace.Settings.ActivityRows:N0} activity rows or grants. Counts describe the captured subset, not server totals." : "";
        Filter();
    }

    private void Filter()
    {
        var search = SearchText.Trim();
        var selected = SelectedSession?.Id;
        Sessions = (Workspace.Live?.Sessions ?? []).Select(s => new SessionRow(s))
            .Where(s => (!AttentionOnly || s.NeedsAttention) && (!BlockedOnly || s.IsBlocked)
                && Search.Matches(search, s.Id.ToString(), s.Database, s.Application, s.Wait, s.State, s.Preview)).ToArray();
        SelectedSession = Sessions.FirstOrDefault(s => s.Id == selected);
        Raise(nameof(FilterSummary));
    }

    partial void OnSessionsChanged(IReadOnlyList<SessionRow> value) => Raise(nameof(NoSessions), nameof(EmptyText));
    partial void OnSelectedSessionChanged(SessionRow? value) => Raise(nameof(HasSelectedSession));
    partial void OnLimitNoticeChanged(string value) => Raise(nameof(HasLimit));
    partial void OnSearchTextChanged(string value) => Filter();
    partial void OnAttentionOnlyChanged(bool value) => Filter();
    partial void OnBlockedOnlyChanged(bool value) => Filter();
}

internal static class Search
{
    public static bool Matches(string search, params string?[] fields) =>
        search.Length == 0 || fields.Any(f => f?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
}
