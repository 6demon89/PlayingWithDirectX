// ============================================================================
// File: TemperaturAxis.cs
// Purpose: Defines the TemperaturAxis class, which formats chart Y-axis tick
//          labels and hover tooltips for temperature measurements in degrees
//          Celsius (°C) used by the DataGathering.Charts control.
//          Think of it like a smart ruler labeler that automatically adds an
//          extra decimal place when you zoom in very closely (< 2 °C span).
// C# keywords used:
//   - "using DataGathering.Charts;": imports the IAxisPreprocessor interface.
//   - "public class": defines an instantiable class implementing an interface.
//   - "=>": expression-bodied member syntax for concise getters and methods.
// ============================================================================

using DataGathering.Charts;

namespace DataGathering.WPF.Models;

/// <summary>
/// Formats Y-axis tick labels and tooltips for temperature measurements in degrees Celsius (°C).
/// </summary>
/// <remarks>
/// Implements <see cref="IAxisPreprocessor"/> from the charting library. Note that the type name
/// <c>TemperaturAxis</c> is intentionally preserved to match existing XAML and ViewModel references.
/// </remarks>
public class TemperaturAxis : IAxisPreprocessor
{
    /// <summary>
    /// Gets the axis title shown along the temperature chart axis.
    /// </summary>
    public string Label => "Temperature";

    /// <summary>
    /// Converts a raw numeric temperature value into a display string with one decimal place (e.g., "21.5 °C").
    /// </summary>
    /// <param name="rawData">Numeric Y-axis value to format.</param>
    /// <returns>Formatted temperature string, or an empty string if <paramref name="rawData"/> is NaN or Infinity.</returns>
    public string DataToText(double rawData) =>
        double.IsFinite(rawData) ? rawData.ToString("0.0 °C") : string.Empty;

    /// <summary>
    /// Formats a temperature value taking into account how zoomed-in the chart axis currently is.
    /// Uses two decimal places when zoomed in tightly (visible span &lt; 2 °C) for finer precision.
    /// </summary>
    /// <param name="rawData">Numeric Y-axis value to format.</param>
    /// <param name="visibleSpan">Difference between the maximum and minimum visible axis values.</param>
    /// <returns>Formatted temperature string, or an empty string if <paramref name="rawData"/> is non-finite.</returns>
    public string DataToText(double rawData, double visibleSpan)
    {
        // Guard against NaN or Infinity values, which have no meaningful text label on an axis.
        if (!double.IsFinite(rawData))
            return string.Empty;

        // Ternary operator (condition ? ifTrue : ifFalse): show 2 decimals when zoomed in (< 2°C span), otherwise 1.
        return visibleSpan < 2d
            ? rawData.ToString("0.00 °C")
            : rawData.ToString("0.0 °C");
    }
}
