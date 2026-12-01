// ============================================================================
// File: Esp3CommandDescriptor.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the Esp3CommandDescriptor record, describing a single ESP3 Common
//   Command entry for UI command palettes, help tooltips, and hex prefills.
//
// Everyday Analogy:
//   Think of Esp3CommandDescriptor as one row in an interactive instruction
//   manual for your USB dongle: it lists the command enum code, its official
//   EnOcean spec name ("CO_RD_VERSION"), a plain-English explanation of what
//   it does, and optional sample parameter bytes you can click to send.
//
// C# Language Notes for Beginners:
//   - "public sealed record": Immutable data type with positional constructor
//     parameters and automatic value equality.
//   - "DefaultParametersHex = \"\"": Optional parameter defaulting to an
//     empty string for commands that take no arguments (like CO_RD_VERSION).
// ============================================================================

namespace UARTLib;

/// <summary>
/// Descriptor for an ESP3 Common Command (used for command palettes and validation).
/// </summary>
/// <remarks>
/// Exposed via <see cref="Esp3CommandFactory.AllCommonCommands"/> so diagnostic UIs can
/// render a searchable list of supported dongle commands with example hex arguments.
/// </remarks>
/// <param name="Command">The ESP3 Common Command enum code.</param>
/// <param name="Name">Official EnOcean specification name (for example, <c>CO_RD_VERSION</c>).</param>
/// <param name="Description">Plain-English summary of what the command does and expects.</param>
/// <param name="DefaultParametersHex">Optional example parameter bytes formatted as space-separated hex.</param>
public sealed record Esp3CommandDescriptor(
    EnOceanCommonCommand Command,
    string Name,
    string Description,
    string DefaultParametersHex = "");
