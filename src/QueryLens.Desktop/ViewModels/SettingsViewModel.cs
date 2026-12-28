using CommunityToolkit.Mvvm.Input;
using QueryLens.Desktop.Services;

namespace QueryLens.Desktop.ViewModels;

public sealed partial class SettingsViewModel(Workspace workspace, Action deleteHistory) : PageViewModel(workspace)
{
    public override string Description => "Changes apply immediately";
    public override bool IsOnDemand => true;
    public override bool CanRefresh => false;

    private AppSettings Current => Workspace.Settings;

    public int[] RefreshChoices => AppSettings.RefreshChoices;
    public int[] BlockedChoices => AppSettings.BlockedChoices;
    public int[] TransactionChoices => AppSettings.TransactionChoices;
    public int[] RunningChoices => AppSettings.RunningChoices;
    public int[] NPlusOneRunChoices => AppSettings.NPlusOneRunChoices;
    public int[] NPlusOneReadingChoices => AppSettings.NPlusOneReadingChoices;
    public int[] ChattyRateChoices => AppSettings.ChattyRateChoices;
    public int[] ChattySpeedChoices => AppSettings.ChattySpeedChoices;
    public int[] ActivityRowChoices => AppSettings.ActivityRowChoices;
    public int[] TopQueryChoices => AppSettings.TopQueryChoices;
    public int[] TableChoices => AppSettings.TableChoices;
    public int[] HistoryChoices => AppSettings.HistoryChoices;
    public int[] IndexChoices => AppSettings.IndexChoices;

    public bool MaskSql { get => Current.MaskSql; set => Workspace.Change(Current with { MaskSql = value }); }
    public bool IsUnmasked => !MaskSql;
    public bool RecordHistory { get => Current.RecordHistory; set => Workspace.Change(Current with { RecordHistory = value }); }
    public int RefreshSeconds { get => Current.RefreshSeconds; set => Workspace.Change(Current with { RefreshSeconds = value }); }
    public int BlockedSeconds { get => Current.BlockedSeconds; set => Workspace.Change(Current with { BlockedSeconds = value }); }
    public int TransactionMinutes { get => Current.TransactionMinutes; set => Workspace.Change(Current with { TransactionMinutes = value }); }
    public int RunningSeconds { get => Current.RunningSeconds; set => Workspace.Change(Current with { RunningSeconds = value }); }
    public int NPlusOneRuns { get => Current.NPlusOneRuns; set => Workspace.Change(Current with { NPlusOneRuns = value }); }
    public int NPlusOneReadings { get => Current.NPlusOneReadings; set => Workspace.Change(Current with { NPlusOneReadings = value }); }
    public int ChattyPerMinute { get => Current.ChattyPerMinute; set => Workspace.Change(Current with { ChattyPerMinute = value }); }
    public int ChattyMilliseconds { get => Current.ChattyMilliseconds; set => Workspace.Change(Current with { ChattyMilliseconds = value }); }
    public int ActivityRows { get => Current.ActivityRows; set => Workspace.Change(Current with { ActivityRows = value }); }
    public int TopQueries { get => Current.TopQueries; set => Workspace.Change(Current with { TopQueries = value }); }
    public int TableLimit { get => Current.Tables; set => Workspace.Change(Current with { Tables = value }); }
    public int HistoryLimit { get => Current.HistoryQueries; set => Workspace.Change(Current with { HistoryQueries = value }); }
    public int IndexLimit { get => Current.IndexRows; set => Workspace.Change(Current with { IndexRows = value }); }

    [RelayCommand]
    private void DeleteHistory() => deleteHistory();

    public void Changed() => Raise(nameof(MaskSql), nameof(IsUnmasked), nameof(RecordHistory), nameof(RefreshSeconds), nameof(BlockedSeconds),
        nameof(TransactionMinutes), nameof(RunningSeconds), nameof(NPlusOneRuns), nameof(NPlusOneReadings), nameof(ChattyPerMinute),
        nameof(ChattyMilliseconds), nameof(ActivityRows), nameof(TopQueries), nameof(TableLimit), nameof(HistoryLimit), nameof(IndexLimit));
}
