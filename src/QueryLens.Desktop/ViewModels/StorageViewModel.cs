using CommunityToolkit.Mvvm.ComponentModel;
using QueryLens.Desktop.Services;

namespace QueryLens.Desktop.ViewModels;

/// <summary>Sizes and index evidence for the connected database.</summary>
public sealed partial class StorageViewModel(Workspace workspace) : PageViewModel(workspace)
{
    private StorageSnapshot? _storage;
    private IReadOnlyList<StatisticRow> _allStatistics = [];
    private int _indexLoad;
    [ObservableProperty] private int _tabIndex;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private IReadOnlyList<TableRow> _tables = [];
    [ObservableProperty] private IReadOnlyList<FileRow> _files = [];
    [ObservableProperty] private IReadOnlyList<IndexRow> _indexCandidates = [];
    [ObservableProperty] private IReadOnlyList<StatisticRow> _statistics = [];
    [ObservableProperty] private bool _showUnchangedStatistics;
    [ObservableProperty] private string _storageNotice = "";
    [ObservableProperty] private string _indexNotice = "";

    private const int IndexTab = 2;
    public Task IndexLoad { get; private set; } = Task.CompletedTask;
    public override string Description => "Connected database only · metadata is cached for 60 seconds";
    public override bool IsOnDemand => TabIndex == IndexTab;
    public override bool CanRefresh => Workspace.CanRun && (TabIndex != IndexTab || Workspace.CanMonitor);
    public bool NoTables => Tables.Count == 0 && !Workspace.IsBusy;
    public bool NoChangedStatistics => _allStatistics.Count > 0 && Statistics.Count == 0;
    public string FilterSummary => $"{Tables.Count:N0} of {_storage?.Tables.Count ?? 0:N0} captured tables · filters run locally";
    public string TableEmptyText => _storage is null ? "No storage sample yet. Check connection status and database permissions above."
        : "No captured tables match this view.";

    protected override void Show()
    {
        SearchText = "";
        if (TabIndex == IndexTab) ShowIndexes();
        else _ = RefreshAsync(false);
    }

    public override Task RefreshAsync(bool force)
    {
        if (TabIndex == IndexTab) { ShowIndexes(); return IndexLoad; }
        return Workspace.RunAsync(async (session, token) =>
        {
            var revision = Workspace.Revision;
            var storage = await session.GetStorageAsync(force, token);
            token.ThrowIfCancellationRequested();
            if (revision != Workspace.Revision) return;
            _storage = storage;
            Files = storage.Files.Select(f => new FileRow(f)).ToArray();
            StorageNotice = storage.IsLimited ? $"Showing the {storage.Tables.Count:N0} largest tables, not the complete database inventory." : "Size figures are allocated space, not storage latency or fragmentation.";
            Workspace.SampleStatus = $"Captured {storage.CapturedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} (local) · 60s cache";
            Filter();
        });
    }

    public override void Clear()
    {
        _storage = null; _indexLoad++;
        Tables = []; Files = []; StorageNotice = "";
        _allStatistics = []; IndexCandidates = []; IndexNotice = "";
        ShowStatistics();
    }

    public void Busy() => Raise(nameof(NoTables));

    private void ShowIndexes()
    {
        if (!IsVisible) return;
        if (!Workspace.CanMonitor)
        {
            IndexNotice = "This login can't view server state, which index evidence needs.";
            return;
        }
        var load = ++_indexLoad;
        IndexLoad = Workspace.RunAsync(async (session, token) =>
        {
            if (load != _indexLoad) return;
            var snapshot = await session.GetIndexesAsync(token);
            if (load != _indexLoad) return;
            IndexCandidates = IndexRow.From(snapshot.Candidates);
            _allStatistics = snapshot.Statistics.Select(s => new StatisticRow(s)).ToArray();
            ShowStatistics();
            IndexNotice = $"{IndexCandidates.Count} suggestions, best first · captured {snapshot.CapturedAt.ToLocalTime():HH:mm:ss} · counted since SQL Server last started.";
        });
    }

    private void Filter()
    {
        var search = SearchText.Trim();
        Tables = (_storage?.Tables ?? []).Select(t => new TableRow(t)).Where(t => Search.Matches(search, t.Name)).ToArray();
        Raise(nameof(FilterSummary));
    }

    private void ShowStatistics()
    {
        Statistics = _allStatistics.Where(r => ShowUnchangedStatistics || r.Modified is not 0).ToArray();
        Raise(nameof(NoChangedStatistics));
    }

    partial void OnTablesChanged(IReadOnlyList<TableRow> value) => Raise(nameof(NoTables), nameof(TableEmptyText));
    partial void OnSearchTextChanged(string value) => Filter();
    partial void OnShowUnchangedStatisticsChanged(bool value) => ShowStatistics();
    partial void OnTabIndexChanged(int value)
    {
        Workspace.SampleStatus = "";
        Raise(nameof(IsOnDemand), nameof(CanRefresh));
        Show();
    }
}
