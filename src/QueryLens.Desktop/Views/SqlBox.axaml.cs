using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using QueryLens.Desktop.Services;

namespace QueryLens.Desktop.Views;

/// <summary>Read-only SQL text with a copy button. It copies exactly what is shown, masked or not.</summary>
public partial class SqlBox : UserControl
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<SqlBox, string?>(nameof(Text));
    private readonly DispatcherTimer _reset = new() { Interval = TimeSpan.FromSeconds(1.5) };

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public SqlBox()
    {
        InitializeComponent();
        _reset.Tick += (_, _) => Reset();
        Show();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty && Box is not null) Show();
    }

    private void Show()
    {
        Box.Text = Text is null ? null : SqlFormatter.Format(Text);
        CopyButton.IsVisible = !string.IsNullOrEmpty(Text);
        Reset();
    }

    private void Reset()
    {
        _reset.Stop();
        CopyLabel.Text = "Copy";
    }

    private async void CopyClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || Box.Text is not { } text) return;
            await clipboard.SetTextAsync(text);
            CopyLabel.Text = "Copied ✓";
        }
        // Another program can hold the clipboard; that mustn't bring the app down.
        catch (Exception) { CopyLabel.Text = "Copy failed"; }
        _reset.Stop();
        _reset.Start();
    }
}
