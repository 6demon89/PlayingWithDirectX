// ============================================================================
// File: EepFieldValue.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the EepFieldValue record, which holds one decoded physical
//   measurement or status item extracted from an EnOcean radio telegram.
//
// Everyday Analogy:
//   Think of a raw radio packet like an unreadable barcode on a shipping box.
//   Once the EEP decoder scans the barcode, it prints neat individual labels
//   such as "Temperature: 22.5 °C" or "Contact: Closed". Each individual label
//   is one EepFieldValue instance.
//
// C# Language Notes for Beginners:
//   - "public sealed record": A compact, immutable reference type designed for
//     storing data. "sealed" prevents other types from inheriting from it, and
//     "record" automatically generates equality comparisons and ToString().
//   - "double?": A nullable floating-point number (can hold a decimal number
//     like 22.5 or "null" when a field is text-only, such as "Closed").
//   - "TELEGRAM_DATA_TYPES?": A nullable enum tagging what kind of telemetry
//     this value represents so charts and databases can route it properly.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Single decoded physical or logical field from an EnOcean Equipment Profile (EEP) telegram.
/// </summary>
/// <remarks>
/// An EnOcean sensor often reports several readings inside a single wireless packet (for example,
/// both temperature and humidity). Each reading is turned into one <see cref="EepFieldValue"/>
/// entry inside <see cref="EepDecodedTelegram.Fields"/>.
/// </remarks>
/// <param name="Name">Human-readable field label (for example, "Temperature" or "Occupancy").</param>
/// <param name="Value">Formatted display value string (for example, "22.5" or "Closed").</param>
/// <param name="Unit">Physical measurement unit (for example, "°C", "% r.h.", "lx", "ppm"), or empty if unitless.</param>
/// <param name="NumericValue">Optional raw numeric value for charting/logging (<c>null</c> for non-numeric text fields).</param>
/// <param name="DataType">Optional standardized <see cref="TELEGRAM_DATA_TYPES"/> category for telemetry routing.</param>
public sealed record EepFieldValue(
    string Name,
    string Value,
    string Unit,
    double? NumericValue = null,
    TELEGRAM_DATA_TYPES? DataType = null);
