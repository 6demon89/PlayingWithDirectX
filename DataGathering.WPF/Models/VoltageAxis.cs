// ============================================================================
// File: VoltageAxis.cs
// Purpose: Defines the VoltageAxis class, which formats chart Y-axis tick
//          labels and hover tooltips for sensor battery or solar-capacitor
//          voltage measurements in millivolts (mV).
// C# keywords used:
//   - "using DataGathering.Charts;": imports the IAxisPreprocessor contract.
//   - "public class": defines an instantiable reference type implementing
//     IAxisPreprocessor.
//   - "=>": expression-bodied member syntax for concise single-expression getters
//     and methods.
// ============================================================================

using DataGathering.Charts;

namespace DataGathering.WPF.Models;

/// <summary>
/// Formats Y-axis tick labels and tooltips for sensor battery/capacitor voltage in millivolts (mV).
/// </summary>
/// <remarks>
/// Implements <see cref="IAxisPreprocessor"/> from <c>DataGathering.Charts</c>, formatting finite
/// readings as whole-number millivolt labels (e.g., "3120 mV") and skipping NaN/Infinity ticks.
/// </remarks>
public class VoltageAxis : IAxisPreprocessor
{
    /// <summary>
    /// Gets the axis title shown along the battery voltage chart axis.
    /// </summary>
    public string Label => "Battery Voltage";

    /// <summary>
    /// Converts a raw millivolt value into a whole-number display string (e.g., "3120 mV").
    /// </summary>
    /// <param name="rawData">Numeric Y-axis value to format.</param>
    /// <returns>Formatted voltage string, or an empty string if <paramref name="rawData"/> is non-finite.</returns>
    public string DataToText(double rawData) =>
        double.IsFinite(rawData) ? rawData.ToString("0 mV") : string.Empty;

    /// <summary>
    /// Converts a raw millivolt value into a whole-number display string regardless of zoom span.
    /// </summary>
    /// <param name="rawData">Numeric Y-axis value to format.</param>
    /// <param name="visibleSpan">Current visible axis span (unused for integer mV labels).</param>
    /// <returns>Formatted voltage string, or an empty string if <paramref name="rawData"/> is non-finite.</returns>
    public string DataToText(double rawData, double visibleSpan) =>
        double.IsFinite(rawData) ? rawData.ToString("0 mV") : string.Empty;
}
