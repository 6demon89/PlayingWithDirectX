// ============================================================================
// File: EEPTelegram.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines a shared interface contract for decoded EnOcean Equipment Profile
//   (EEP) telegrams. Think of it as a "universal plug": any telegram decoder
//   that implements EEPTelegram guarantees callers can read a uniform list of
//   TelegramTypeData sensor measurements without knowing the specific model.
//
// C# Keywords Used Here:
//   - "public interface": Defines a contract of properties/methods with no
//     implementation body; classes opt in using ": EEPTelegram".
//   - "List<TelegramTypeData>": A generic strongly-typed list holding
//     measurement pairs.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Common interface implemented by decoded EEP telegrams that expose normalized <see cref="TelegramTypeData"/> readings.
/// </summary>
/// <remarks>
/// Allows telemetry pipelines and UI views to consume normalized sensor values uniformly across different EEP decoders.
/// </remarks>
public interface EEPTelegram
{
    /// <summary>Gets the collection of normalized sensor/actuator data points extracted from the telegram.</summary>
    public List<TelegramTypeData> DataCollection { get; }
}
