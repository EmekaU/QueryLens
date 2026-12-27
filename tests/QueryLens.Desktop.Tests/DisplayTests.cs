using QueryLens.Desktop.ViewModels;
using QueryLens.Desktop.Views;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Input;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class DisplayTests
{
    [Theory]
    [InlineData(0, "0 ms")]
    [InlineData(0.0005, "500 ns")]
    [InlineData(0.25, "250 µs")]
    [InlineData(40, "40 ms")]
    [InlineData(2000, "2 s")]
    [InlineData(9300, "9.3 s")]
    [InlineData(59_999, "1 min")]
    [InlineData(125_000, "2 min 5 s")]
    [InlineData(3_900_000, "1 h 5 min")]
    public void Durations_use_a_readable_unit(double milliseconds, string expected) =>
        Assert.Equal(expected, Display.Duration(milliseconds).Replace(',', '.'));

    [Fact]
    public void Index_suggestions_are_ranked_and_overlaps_pointed_out()
    {
        static QueryLens.Data.Models.MissingIndex Index(string table, string? includes, double score) =>
            new("dbo", table, "[Id]", null, includes, 1, 0, 50, score);
        var rows = IndexRow.From([Index("A", null, 1), Index("B", null, 2), Index("A", "[Name]", 3)]);
        Assert.Equal(["Same keys as #3", "", "Same keys as #1"], [rows[0].Overlap, rows[1].Overlap, rows[2].Overlap]);
    }

    [Theory]
    [InlineData("LCK_M_X", "locked")]
    [InlineData("PAGEIOLATCH_SH", "from disk")]
    [InlineData("PAGELATCH_EX", "same page in memory")]
    [InlineData("SOMETHING_NEW", "No plain description")]
    public void Waits_are_described_in_plain_words(string wait, string expected) =>
        Assert.Contains(expected, WaitHelp.Describe(wait));

    [AvaloniaFact]
    public async Task The_copy_button_puts_the_shown_sql_on_the_clipboard()
    {
        var box = new SqlBox { Text = "SELECT ?" };
        var window = new Window { Content = box };
        window.Show();
        var button = box.FindControl<Button>("CopyButton")!;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("SELECT ?", await window.Clipboard!.TryGetTextAsync());
        box.Text = "";
        Assert.False(button.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_typed_time_applies_on_enter_and_nonsense_is_put_back()
    {
        var box = new TimeBox { Time = new TimeSpan(9, 5, 0) };
        Assert.Equal("09:05", box.Text);
        void Enter(string text)
        {
            box.Text = text;
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        }
        Enter("14:30");
        Assert.Equal(new TimeSpan(14, 30, 0), box.Time);
        Enter("25:99");
        Assert.Equal(new TimeSpan(14, 30, 0), box.Time);
        Assert.Equal("14:30", box.Text);
    }
}
