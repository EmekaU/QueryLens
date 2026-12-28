using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace QueryLens.Desktop.Views;

/// <summary>A from and to date and time, shown as one control.</summary>
public partial class RangePicker : UserControl
{
    public static readonly StyledProperty<DateTime?> FromDateProperty =
        AvaloniaProperty.Register<RangePicker, DateTime?>(nameof(FromDate), defaultBindingMode: BindingMode.TwoWay);
    public DateTime? FromDate { get => GetValue(FromDateProperty); set => SetValue(FromDateProperty, value); }
    public static readonly StyledProperty<TimeSpan?> FromTimeProperty =
        AvaloniaProperty.Register<RangePicker, TimeSpan?>(nameof(FromTime), defaultBindingMode: BindingMode.TwoWay);
    public TimeSpan? FromTime { get => GetValue(FromTimeProperty); set => SetValue(FromTimeProperty, value); }
    public static readonly StyledProperty<DateTime?> ToDateProperty =
        AvaloniaProperty.Register<RangePicker, DateTime?>(nameof(ToDate), defaultBindingMode: BindingMode.TwoWay);
    public DateTime? ToDate { get => GetValue(ToDateProperty); set => SetValue(ToDateProperty, value); }
    public static readonly StyledProperty<TimeSpan?> ToTimeProperty =
        AvaloniaProperty.Register<RangePicker, TimeSpan?>(nameof(ToTime), defaultBindingMode: BindingMode.TwoWay);
    public TimeSpan? ToTime { get => GetValue(ToTimeProperty); set => SetValue(ToTimeProperty, value); }

    public RangePicker() => InitializeComponent();
}
