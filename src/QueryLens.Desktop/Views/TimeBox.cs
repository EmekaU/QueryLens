using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace QueryLens.Desktop.Views;

/// <summary>A 24-hour time typed as HH:mm. It takes effect on Enter or on leaving the box.</summary>
public sealed class TimeBox : TextBox
{
    public static readonly StyledProperty<TimeSpan?> TimeProperty =
        AvaloniaProperty.Register<TimeBox, TimeSpan?>(nameof(Time), defaultBindingMode: BindingMode.TwoWay);

    public TimeSpan? Time { get => GetValue(TimeProperty); set => SetValue(TimeProperty, value); }
    protected override Type StyleKeyOverride => typeof(TextBox);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TimeProperty) Show();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Commit();
        base.OnKeyDown(e);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        Commit();
    }

    // Anything that isn't a time puts the previous one back.
    private void Commit()
    {
        if (TimeOnly.TryParseExact(Text?.Trim(), ["H:mm", "HHmm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            SetCurrentValue(TimeProperty, time.ToTimeSpan());
        Show();
    }

    private void Show() => Text = Time is { } time ? time.ToString(@"hh\:mm", CultureInfo.InvariantCulture) : "";
}
