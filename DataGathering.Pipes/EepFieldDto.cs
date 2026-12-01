// ============================================================================
// File: EepFieldDto.cs
// Role: Data Transfer Object (`EepFieldDto`) representing one decoded
//       EnOcean Equipment Profile (EEP) sensor/switch field inside a packet.
//
// How Named Pipes IPC works in this solution:
//   When CoreService decodes a radio packet (Esp3PacketDto), a single packet
//   often contains several human-meaningful readings (for example,
//   Temperature = 21.5 °C and Humidity = 48 %). CoreService packs each
//   reading into an EepFieldDto inside Esp3PacketDto.DecodedFields and sends
//   it across the Named Pipe so DataGathering.WPF can render tables and charts
//   without needing to re-parse raw radio bits.
//
// C# keywords used in this file:
//   `public sealed class` (plain data container that cannot be subclassed),
//   `double?` (a nullable floating-point number that can hold a decimal number
//   or `null` when a field is non-numeric like "Button A Pressed"), and
//   `= string.Empty` (prevents null text defaults).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO representing a single decoded EnOcean Equipment Profile (EEP) field inside a packet
/// (for example, Temperature = 21.5 °C).
/// </summary>
public sealed class EepFieldDto
{
    /// <summary>Gets or sets the field's display name (e.g., "Temperature").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the formatted value text (e.g., "21.5").</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>Gets or sets the measurement unit (e.g., "°C", "%").</summary>
    public string Unit { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional numeric value for charting or calculations (<c>double?</c> allows <c>null</c>).</summary>
    public double? NumericValue { get; set; }
}
