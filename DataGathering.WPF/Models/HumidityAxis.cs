// ============================================================================
// File: HumidityAxis.cs
// Purpose: Defines the HumidityAxis class, which formats chart Y-axis tick
//          labels and hover tooltips for relative humidity measurements in
//          percent (%). Think of it like a smart ruler labeler that automatically
//          adds an extra decimal place when you zoom in very closely.
// C# keywords used:
//   - "using DataGathering.Charts;": imports the charting library's
//     IAxisPreprocessor interface.
//   - "public class": defines an instantiable reference type visible to
//     ViewModels and chart controls.
//   - "=>": expression-bodied member syntax for concise single-expression getters
//     and methods.
// ============================================================================

using DataGathering.Charts;

namespace DataGathering.WPF.Models;

/// <summary>
/// Formats Y-axis tick labels and tooltips for relative humidity measurements in percent (%).
/// </summary>
/// <remarks>
/// Implements <see cref="IAxisPreprocessor"/> from <c>DataGathering.Charts</c> so the GPU chart
/// knows how to title the Y-axis and turn raw floating-point numbers into readable percentage strings.
/// </remarks>
public class HumidityAxis : IAxisPreprocessor
{
    /// <summary>
    /// Gets the axis title shown along the humidity chart axis.
    /// </summary>
    public string Label => "Humidity";

    /// <summary>
    /// Converts a raw numeric humidity value into a display string with one decimal place (e.g., "48.0 %").
    /// </summary>
    /// <param name="rawData">Numeric Y-axis value to format.</param>
    /// <returns>Formatted humidity string, or an empty string if <paramref name="rawData"/> is non-finite.</returns>
    public string DataToText(double rawData) =>
        double.IsFinite(rawData) ? rawData.ToString("0.0 %") : string.Empty;

    /// <summary>
    /// Formats a humidity value with extra decimal precision when the visible axis span is narrow (&lt; 2 %).
    /// </summary>
    /// <param name="rawData">Numeric Y-axis value to format.</param>
    /// <param name="visibleSpan">Difference between the maximum and minimum visible axis values.</param>
    /// <returns>Formatted humidity string, or an empty string if <paramref name="rawData"/> is non-finite.</returns>
    public string DataToText(double rawData, double visibleSpan)
    {
        // Return empty text for NaN/Infinity so invalid ticks are skipped cleanly.
        if (!double.IsFinite(rawData))
            return string.Empty;

        // Show two decimals when zoomed into a span smaller than 2%, otherwise one decimal.
        return visibleSpan < 2d
            ? rawData.ToString("0.00 %")
            : rawData.ToString("0.0 %");
    }
}
