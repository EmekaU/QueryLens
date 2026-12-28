using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using QueryLens.Desktop.ViewModels;

namespace QueryLens.Desktop.Views;

public partial class MeasurementsView : UserControl
{
    public MeasurementsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => CopyHash.Content = "Copy hash";
    }

    private async void CopyHashClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || DataContext is not Measurements { QueryHash: { } hash }) return;
            await clipboard.SetTextAsync(hash);
            CopyHash.Content = "Copied ✓";
        }
        // Another program can hold the clipboard; that mustn't bring the app down.
        catch (Exception) { CopyHash.Content = "Copy failed"; }
    }
}
