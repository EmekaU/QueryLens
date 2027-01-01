using Avalonia.Data.Converters;

namespace QueryLens.Desktop.Views;

public static class CellTip
{
    /// <summary>Empty cells get no tooltip.</summary>
    public static readonly FuncValueConverter<string?, string?> Convert = new(text => string.IsNullOrEmpty(text) ? null : text);
}
