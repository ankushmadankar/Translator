using System.Globalization;
using System.Windows.Data;

namespace Translator.Converters;

/// <summary>
/// Converts between an enum value and a boolean for radio-button style bindings.
/// </summary>
public sealed class EnumToBooleanConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is true)
        {
            return Enum.Parse(targetType, parameter?.ToString() ?? string.Empty, ignoreCase: true);
        }

        return Binding.DoNothing;
    }
}
