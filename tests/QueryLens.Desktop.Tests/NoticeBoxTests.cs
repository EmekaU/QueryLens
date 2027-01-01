using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using QueryLens.Desktop.Views;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class NoticeBoxTests
{
    [AvaloniaFact]
    public void A_closed_notice_stays_closed_until_its_message_changes()
    {
        var box = new NoticeBox { Text = "first" };
        var window = new Window { Content = box };
        window.Show();
        var close = box.GetVisualDescendants().OfType<Button>().Single();
        void Close() => close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.True(box.IsVisible);
        Close();
        Assert.False(box.IsVisible);
        box.Text = "second";
        Assert.True(box.IsVisible);
        Close();
        box.Text = "";
        box.Text = "second";
        Assert.True(box.IsVisible);

        Close();
        box.CanClose = false;
        Assert.True(box.IsVisible);
        Assert.False(close.IsVisible);
        window.Close();
    }
}
