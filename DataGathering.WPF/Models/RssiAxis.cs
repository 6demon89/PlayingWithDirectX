// ============================================================================
// File: RssiAxis.cs
// Purpose: Defines the RssiAxis class, which formats chart Y-axis tick labels
//          and hover tooltips for wireless radio signal strength (RSSI) in dBm
//          (for example, "-68 dBm").
// C# keywords used:
//   - "using DataGathering.Charts;": imports the IAxisPreprocessor interface.
//   - "public class": defines an instantiable class implementing an interface.
//   - "=>": expression-bodied property/method syntax for concise one-liners.
// ============================================================================

using DataGathering.Charts;

namespace DataGathering.WPF.Models;

/// <summary>
/// Formats Y-axis tick labels and tooltips for radio signal strength (RSSI) in dBm.
/// </summary>
/// <remarks>
/// Implements <see cref="IAxisPreprocessor"/> from <c>DataGathering.Charts</c>. Values closer to 0
/// (e.g. -55 dBm) represent stronger radio reception than values further below zero (e.g. -92 dBm).
/// </remarks>
public class RssiAxis : IAxisPreprocessor
{
    /// <summary>
    /// Gets the axis title shown along the RSSI signal chart axis.
    /// </summary>
    public string Label => "Signal (RSSI)";

    /// <summary>
    /// Converts a raw RSSI value into a whole-number dBm string (e.g., "-68 dBm").
    /// </summary>
    /// <param name="rawData">Numeric Y-axis value to format.</param>
    /// <returns>Formatted RSSI string, or an empty string if <paramref name="rawData"/> is non-finite.</returns>
    public string DataToText(double rawData) =>
        double.IsFinite(rawData) ? rawData.ToString("0 dBm") : string.Empty;

    /// <summary>
    /// Converts a raw RSSI value into a whole-number dBm string regardless of zoom span.
    /// </summary>
    /// <param name="rawData">Numeric Y-axis value to format.</param>
    /// <param name="visibleSpan">Current visible axis span (unused for integer dBm labels).</param>
    /// <returns>Formatted RSSI string, or an empty string if <paramref name="rawData"/> is non-finite.</returns>
    public string DataToText(double rawData, double visibleSpan) =>
        double.IsFinite(rawData) ? rawData.ToString("0 dBm") : string.Empty;
}
