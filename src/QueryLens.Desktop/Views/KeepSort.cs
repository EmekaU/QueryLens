using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;

namespace QueryLens.Desktop.Views;

/// <summary>Keeps the chosen column sort when a refresh hands a table a new set of rows.</summary>
public static class KeepSort
{
    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<DataGrid, bool>("Enabled", typeof(KeepSort));
    private static readonly AttachedProperty<IDataGridCollectionView?> LastViewProperty =
        AvaloniaProperty.RegisterAttached<DataGrid, IDataGridCollectionView?>("LastView", typeof(KeepSort));

    static KeepSort() => EnabledProperty.Changed.AddClassHandler<DataGrid>((grid, _) =>
    {
        grid.PropertyChanged -= Restore;
        if (!grid.GetValue(EnabledProperty)) return;
        grid.SetValue(LastViewProperty, grid.CollectionView);
        grid.PropertyChanged += Restore;
    });

    public static bool GetEnabled(DataGrid grid) => grid.GetValue(EnabledProperty);
    public static void SetEnabled(DataGrid grid, bool value) => grid.SetValue(EnabledProperty, value);

    private static void Restore(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property != DataGrid.ItemsSourceProperty || sender is not DataGrid grid) return;
        var (last, next) = (grid.GetValue(LastViewProperty), grid.CollectionView);
        if (last is not null && next is not null && !ReferenceEquals(last, next) && next.SortDescriptions.Count == 0)
            foreach (var sort in last.SortDescriptions) next.SortDescriptions.Add(sort);
        if (next is not null) grid.SetValue(LastViewProperty, next);
    }
}
