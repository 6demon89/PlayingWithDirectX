// ============================================================================
// File: EqualsStringConverter.cs
// Role in WPF MVVM Architecture:
//   A value converter used in XAML UI bindings to compare two text strings
//   and return true if they match (false otherwise). For example, a RadioButton
//   or filter "chip" in the UI can bind its IsChecked property to both the
//   chip's own name and the ViewModel's SelectedCategory string via a
//   <MultiBinding>; this converter tells WPF whether that chip is currently active.
// ============================================================================

using System.Globalization;
using System.Windows.Data;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Compares two string values for XAML RadioButton chip active state binding.
/// Implements WPF's <see cref="IMultiValueConverter"/> so a single UI property can
/// depend on two separate bound values passed as an <c>object[]</c> array.
/// Marked <c>sealed</c> so no other class can inherit from it (a minor optimization).
/// </summary>
public sealed class EqualsStringConverter : IMultiValueConverter
{
    /// <summary>
    /// Compares the first two bound values as strings using an exact character-by-character check.
    /// Called automatically by WPF whenever either of the bound inputs changes.
    /// </summary>
    /// <param name="values">Array of values produced by the XAML <c>MultiBinding</c> (expects at least 2 items).</param>
    /// <param name="targetType">The type expected by the UI target property (typically <c>bool</c>).</param>
    /// <param name="parameter">Optional extra parameter from XAML (unused here).</param>
    /// <param name="culture">Culture information for locale-aware formatting (unused because comparison is ordinal).</param>
    /// <returns><c>true</c> if the first two values are both strings and match exactly; otherwise <c>false</c>.</returns>
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        // Pattern matching ("is { Length: >= 2 }") checks that the array is non-null, has at least 2 elements,
        // and safely casts values[0] to string 'a' and values[1] to string 'b'.
        if (values is { Length: >= 2 } && values[0] is string a && values[1] is string b)
            // Compare the two strings using exact Unicode code-point equality (case-sensitive, culture-independent).
            return string.Equals(a, b, StringComparison.Ordinal);

        // If either input is missing, null, or not a string (for example, DependencyProperty.UnsetValue at startup), return false.
        return false;
    }

    /// <summary>
    /// Reverse conversion from a single UI value back to multiple source values.
    /// Not needed for one-way chip active-state checks, so it throws <see cref="NotSupportedException"/>.
    /// </summary>
    /// <param name="value">The UI value being converted back.</param>
    /// <param name="targetTypes">Expected types for each source binding.</param>
    /// <param name="parameter">Optional XAML converter parameter.</param>
    /// <param name="culture">Culture information.</param>
    /// <returns>Never returns; always throws <see cref="NotSupportedException"/>.</returns>
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

