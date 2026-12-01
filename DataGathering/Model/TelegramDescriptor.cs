// ============================================================================
// File: DataGathering/Model/TelegramDescriptor.cs
// Purpose: Defines the TelegramDescriptor immutable record in the MAUI app,
//          which acts like a formatted display badge pairing a sensor reading
//          name (Property) with its human-readable value (Value).
// Solution Role: Produced by DataGathering.Model.STM550BEncoder and bound to
//                the MAUI ListView so users can read decoded sensor values.
// C# Keywords: namespace, public, record, string.
// ============================================================================

namespace DataGathering.Model;

/// <summary>
/// Immutable key-value record representing one decoded sensor field for display in the UI ListView.
/// </summary>
/// <remarks>
/// Think of <see cref="TelegramDescriptor"/> as a single name/value row card in the app's sensor readout list.
/// </remarks>
/// <param name="Property">Name of the decoded field (e.g., &quot;TEMPERATURE&quot;, &quot;HUMIDITY&quot;, &quot;Sequence Counter&quot;).</param>
/// <param name="Value">Formatted human-readable measurement or hex string (e.g., &quot;22.50 °C&quot;).</param>
public record TelegramDescriptor(string Property, string Value);
