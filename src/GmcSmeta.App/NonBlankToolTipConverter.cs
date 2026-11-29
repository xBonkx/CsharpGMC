using System.Globalization;
using System.Windows.Data;

namespace GmcSmeta.App;

/// <summary>WPF opens a popup even for an empty string. Null suppresses
/// the popup entirely; keep meaningful formula/warning/name text intact.</summary>
public sealed class NonBlankToolTipConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text && !string.IsNullOrWhiteSpace(text) ? text : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
