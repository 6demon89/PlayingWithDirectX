// ============================================================================
// File: EepProfileInfo.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the EepProfileInfo record, which stores catalog metadata for a
//   supported EnOcean Equipment Profile (EEP) such as "A5-04-01" or "F6-02-01".
//
// Everyday Analogy:
//   An EnOcean Equipment Profile (EEP) is like a recipe card for a specific
//   sensor model. Every sensor sends raw bytes over the air, and the EEP code
//   (RORG-FUNC-TYPE, such as "A5-04-01") tells the software which recipe card
//   explains how to convert those bytes into °C, % humidity, or button clicks.
//
// C# Language Notes for Beginners:
//   - "public sealed record": Defines an immutable data-holder class with
//     positional constructor parameters and automatic value-based equality.
//   - "byte": An 8-bit unsigned integer (0 to 255), matching the 1-byte Func
//     and Type codes in the EnOcean specification.
//   - "= \"\"": Default parameter value so callers can omit SamplePayloadHex
//     if no sample test payload is needed.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Metadata describing a supported EnOcean Equipment Profile (EEP).
/// </summary>
/// <remarks>
/// Used by <see cref="EepRegistry.SupportedProfiles"/> to list known sensor and actuator
/// profiles in UI pickers, test simulators, and diagnostic tools.
/// </remarks>
/// <param name="ProfileId">Standard 3-part EEP code formatted as <c>RORG-FUNC-TYPE</c> (for example, "A5-04-01").</param>
/// <param name="Rorg">The top-level RORG telegram family.</param>
/// <param name="Func">The 1-byte EEP Function code.</param>
/// <param name="Type">The 1-byte EEP Type variant code.</param>
/// <param name="Title">Plain-English name describing the sensor or actuator profile.</param>
/// <param name="SamplePayloadHex">Example payload bytes in hex for testing or UI prefill.</param>
public sealed record EepProfileInfo(
    string ProfileId,
    EnOceanRorg Rorg,
    byte Func,
    byte Type,
    string Title,
    string SamplePayloadHex = "");
