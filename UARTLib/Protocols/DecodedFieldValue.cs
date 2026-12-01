// ============================================================================
// File: DecodedFieldValue.cs
// Role: Immutable record representing a single decoded field extracted from a
//       serial packet (for example, Name = "Temperature", Value = "21.50",
//       Unit = "°C", NumericValue = 21.50, Role = null).
//       Think of it like one "labeled sticky note" attached to a decoded packet:
//       it carries both the formatted display string for the UI and an optional
//       raw/scaled number for graphs, alerts, or semantic role matching.
// C# Keywords Used:
//   - public: Visible to UI log grids, chart viewers, and packet decoders.
//   - sealed: Prevents inheritance from this record type.
//   - record: Reference type with concise positional constructor syntax,
//     value-based equality, and immutable init-only properties.
//   - double? / string?: Nullable types for optional numeric values and roles.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Represents a single decoded field extracted from a packet (e.g., Temperature = "21.50" "°C").
/// </summary>
/// <remarks>
/// Declared <c>public sealed record</c>: an immutable reference type with automatic value equality
/// and concise constructor syntax; optional parameters at the end default to <c>null</c>.
/// </remarks>
/// <param name="Name">Field name from the protocol or EEP definition.</param>
/// <param name="Value">Formatted human-readable value string.</param>
/// <param name="Unit">Engineering unit (e.g., "dBm", "°C", or empty string).</param>
/// <param name="NumericValue">Optional raw/scaled numeric value for charting or thresholds.</param>
/// <param name="Role">Optional semantic role (e.g., "sender", "rssi", "returncode").</param>
public sealed record DecodedFieldValue(
    string Name,
    string Value,
    string Unit,
    double? NumericValue = null,
    string? Role = null);
