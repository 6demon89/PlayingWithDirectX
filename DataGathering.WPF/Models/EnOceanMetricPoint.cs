// ============================================================================
// File: EnOceanMetricPoint.cs
// Purpose: Represents a single decoded physical measurement (such as
//          "Temperature = 21.8 °C" or "Rocker Switch = 1") extracted from an
//          EnOcean radio telegram so it can be grouped and plotted on charts.
// C# keywords used:
//   - "public sealed record": immutable, non-inheritable record type with
//     concise positional properties and built-in equality comparison.
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Represents a single decoded measurement point extracted from an EnOcean telegram
/// (for example, Temperature = 21.8 °C, or Rocker Switch = Pressed).
/// </summary>
/// <remarks>
/// One radio telegram can contain multiple <see cref="EnOceanMetricPoint"/> items
/// (for instance, both Temperature and Relative Humidity from an A5-04-01 sensor).
/// </remarks>
/// <param name="MetricKey">Machine-readable identifier for grouping points into chart series (e.g., "TMP").</param>
/// <param name="DisplayName">Human-readable metric label shown in the UI (e.g., "Temperature").</param>
/// <param name="Unit">Unit string (e.g., "°C", "%", "lx", or empty for discrete states).</param>
/// <param name="Value">Numeric value of the measurement (discrete states are mapped to numeric codes).</param>
/// <param name="IsDiscrete"><c>true</c> for step/boolean/enum states (buttons, contacts); <c>false</c> for continuous analog values.</param>
public sealed record EnOceanMetricPoint(
    string MetricKey,
    string DisplayName,
    string Unit,
    double Value,
    bool IsDiscrete);
