// ============================================================================
// File: IlluminationAxis.cs
// Purpose: Defines the IlluminationAxis class, which formats chart Y-axis tick
//          labels and hover tooltips for ambient light measurements in lux (lx).
//          Think of it like a label stamp that turns raw numbers like 350.0 into
//          clean whole-number "350 lx" labels on the chart edge.
// C# keywords used:
//   - "using DataGathering.Charts;": imports the IAxisPreprocessor interface.
//   - "public class": defines an instantiable class implementing an interface.
//   - "=>": expression-bodied property/method shorthand for returning a single
//     expression directly without braces.
// ============================================================================

using DataGathering.Charts;

namespace DataGathering.WPF.Models;

/// <summary>
/// Formats Y-axis tick labels and tooltips for ambient light (illumination) measurements in lux (lx).
/// </summary>
/// <remarks>
/// Implements <see cref="IAxisPreprocessor"/> from <c>DataGathering.Charts</c>. Because light levels
/// are typically read in whole lux units, both overloads format values without decimal places.
/// </remarks>
public class IlluminationAxis : IAxisPreprocessor
{
    /// <summary>
    /// Gets the axis title shown along the illumination chart axis.
    /// </summary>
    public string Label => "Illumination";

    /// <summary>
    /// Converts a raw lux value into a whole-number display string (e.g., "350 lx").
    /// </summary>
    /// <param name="rawData">Numeric Y-axis value to format.</param>
    /// <returns>Formatted lux string, or an empty string if <paramref name="rawData"/> is non-finite.</returns>
    public string DataToText(double rawData) =>
        double.IsFinite(rawData) ? rawData.ToString("0 lx") : string.Empty;

    /// <summary>
    /// Converts a raw lux value into a whole-number display string regardless of zoom span.
    /// </summary>
    /// <param name="rawData">Numeric Y-axis value to format.</param>
    /// <param name="visibleSpan">Current visible axis span (unused for integer lux labels).</param>
    /// <returns>Formatted lux string, or an empty string if <paramref name="rawData"/> is non-finite.</returns>
    public string DataToText(double rawData, double visibleSpan) =>
        double.IsFinite(rawData) ? rawData.ToString("0 lx") : string.Empty;
}
