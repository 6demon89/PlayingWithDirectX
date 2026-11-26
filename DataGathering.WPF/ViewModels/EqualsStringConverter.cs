using System.Globalization;
using System.Windows.Data;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Compares two string values for XAML RadioButton chip active state binding.
/// </summary>
public sealed class EqualsStringConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is { Length: >= 2 } && values[0] is string a && values[1] is string b)
            return string.Equals(a, b, StringComparison.Ordinal);
        return false;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

