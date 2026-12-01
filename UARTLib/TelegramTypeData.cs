// ============================================================================
// File: TelegramTypeData.cs
// Role in UART / EnOcean Hardware Layer:
//   A lightweight label-and-value pair (for example, Temperature = 22.5) used
//   by decoded EEP telegrams. Think of it like a single sticky note on a
//   sensor reading: one side names what was measured (TELEGRAM_DATA_TYPES),
//   and the other side holds the numeric value (double).
//
// C# Keywords Used Here:
//   - "public struct": Declares a lightweight value type stored inline rather
//     than allocated as a heap object like a "class".
//   - "double": 64-bit floating-point number capable of storing decimals.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Lightweight value-type pair linking a <see cref="TELEGRAM_DATA_TYPES"/> category to a numeric <c>double</c> reading.
/// </summary>
/// <remarks>
/// C# note: A <c>struct</c> is a value type stored inline rather than on the managed heap like a <c>class</c>.
/// </remarks>
public struct TelegramTypeData
{
    /// <summary>
    /// Initializes a new <see cref="TelegramTypeData"/> measurement pair.
    /// </summary>
    /// <param name="type">The semantic category of the reading (for example, Temperature or Occupancy).</param>
    /// <param name="data">The numeric measurement value.</param>
    public TelegramTypeData(TELEGRAM_DATA_TYPES type, double data)
    {
        // Store the measurement category and numeric reading into the struct's properties.
        Type = type;
        Data = data;
    }

    /// <summary>Gets or sets the semantic measurement category.</summary>
    public TELEGRAM_DATA_TYPES Type { get; set; }

    /// <summary>Gets or sets the numeric measurement value.</summary>
    public double Data { get; set; }
}
