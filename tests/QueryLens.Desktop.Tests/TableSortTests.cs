using System.ComponentModel;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using QueryLens.Desktop.ViewModels;
using QueryLens.Desktop.Views;
using QueryLens.History;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class TableSortTests
{
    [AvaloniaFact]
    public void What_ran_sorts_by_time_and_session_numbers_not_their_text()
    {
        static RequestRow Row(int session, long milliseconds, int? blockedBy) => new(new RecordedRequest(
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, session, "example", null, null, milliseconds, blockedBy, "", null));
        var rows = new DataGridCollectionView(new[] { Row(1, 607_000, 100), Row(2, 1_500, null), Row(3, 10_730, 63), Row(4, 218, 9) });

        var view = new QueriesView();
        var grid = view.GetLogicalDescendants().OfType<DataGrid>().Single(g => g.Columns.Any(c => c.Header is "Seen")
            && g.Columns.Any(c => c.Header is "Statement"));
        grid.ItemsSource = rows;
        var window = new Window { Content = grid.Parent is Panel parent && parent.Children.Remove(grid) ? grid : view };
        window.Show();

        int[] SortedBy(string header)
        {
            grid.Columns.Single(c => c.Header as string == header).Sort(ListSortDirection.Ascending);
            Dispatcher.UIThread.RunJobs();
            return rows.Cast<RequestRow>().Select(r => r.Session).ToArray();
        }
        Assert.Equal([4, 2, 3, 1], SortedBy("Longest"));
        Assert.Equal([2, 4, 3, 1], SortedBy("Blocked by"));

        // A refresh replaces the rows; the chosen order has to stay.
        SortedBy("Longest");
        grid.ItemsSource = rows.Cast<RequestRow>().Reverse().ToArray();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([4, 2, 3, 1], grid.CollectionView.Cast<RequestRow>().Select(r => r.Session));
        window.Close();
    }
}
