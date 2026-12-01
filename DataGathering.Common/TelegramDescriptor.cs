// ============================================================================
// File: DataGathering.Common/TelegramDescriptor.cs
// Purpose: Defines the TelegramDescriptor immutable record, which works like a
//          labeled gauge card pairing one sensor measurement name (Property)
//          with its formatted reading (Value).
// Solution Role: Produced by STM550BEncoder when decoding raw EnOcean STM 550B
//                BLE sensor packets into human-readable name/value pairs.
// C# Keywords: namespace, public, record, string.
// ============================================================================

namespace DataGathering.Common;

/// <summary>
/// Represents a single decoded sensor measurement as a human-readable name/value pair
/// (for example, Property = &quot;TEMPERATURE&quot;, Value = &quot;22.50 °C&quot;).
/// </summary>
/// <remarks>
/// Think of this <c>record</c> as a single label sticker on a sensor report:
/// one side names what was measured, and the other side holds the formatted text value.
/// </remarks>
/// <param name="Property">The name of the sensor measurement or metadata field.</param>
/// <param name="Value">The formatted measurement value with units or an error description.</param>
public record TelegramDescriptor(string Property, string Value);
