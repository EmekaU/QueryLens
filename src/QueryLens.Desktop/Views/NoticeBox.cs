using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace QueryLens.Desktop.Views;

/// <summary>A yellow message the user can close. It comes back when the message changes.</summary>
public sealed class NoticeBox : Border
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<NoticeBox, string?>(nameof(Text));
    public static readonly StyledProperty<bool> CanCloseProperty = AvaloniaProperty.Register<NoticeBox, bool>(nameof(CanClose), true);

    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _close = new()
    {
        Content = "✕", Background = Brushes.Transparent, BorderThickness = new(0), Padding = new(6, 0), MinHeight = 0,
        VerticalAlignment = VerticalAlignment.Top
    };
    private string? _closed;

    public NoticeBox()
    {
        Classes.Add("notice");
        AutomationProperties.SetName(_close, "Close message");
        ToolTip.SetTip(_close, "Close");
        _close.Click += (_, _) => { _closed = Text; IsVisible = false; };
        Grid.SetColumn(_close, 1);
        Child = new Grid { ColumnDefinitions = new("*,Auto"), Children = { _message, _close } };
        IsVisible = false;
    }

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public bool CanClose { get => GetValue(CanCloseProperty); set => SetValue(CanCloseProperty, value); }
    // Styled like any other notice.
    protected override Type StyleKeyOverride => typeof(Border);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CanCloseProperty) _close.IsVisible = CanClose;
        if (change.Property != TextProperty && change.Property != CanCloseProperty) return;
        var text = Text ?? "";
        // Once the message has gone, the same one appearing again is news.
        if (text.Length == 0) _closed = null;
        _message.Text = text;
        IsVisible = text.Length > 0 && (!CanClose || text != _closed);
    }
}
