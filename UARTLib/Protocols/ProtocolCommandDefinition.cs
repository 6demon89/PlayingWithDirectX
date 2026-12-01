// ============================================================================
// File: ProtocolCommandDefinition.cs
// Role: JSON-mapped blueprint for a command the user or application can send to
//       the connected serial device (such as reading firmware version, resetting
//       the chip, or sending an AT command).
//       Think of it like a "menu item" for the transmitter: it holds the command
//       name, opcode/text, parameter definitions, default hex payloads, and
//       whether to wait for a response frame after sending.
// C# Keywords Used:
//   - public: Visible to UI command builders, ProtocolFrameCodec, and JSON.
//   - sealed: Prevents subclassing.
//   - byte: 8-bit unsigned integer (0..255) for binary packet type headers.
//   - string?: Nullable strings for mutually optional binary/raw/text modes.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Describes a command the user or application can send to the connected serial device.
/// </summary>
/// <remarks>
/// Consumed by <see cref="ProtocolFrameCodec.BuildCommand"/> to construct outgoing wire bytes.
/// </remarks>
public sealed class ProtocolCommandDefinition
{
    /// <summary>Unique command identifier (e.g., "co_rd_version").</summary>
    /// <remarks>Referenced by <see cref="ProtocolDefinition.FindCommand"/> and <see cref="ProbeStepDefinition.CommandId"/>.</remarks>
    public string Id { get; set; } = string.Empty;

    /// <summary>Human-readable command title.</summary>
    /// <remarks>Shown in UI command buttons and dropdowns.</remarks>
    public string Name { get; set; } = string.Empty;

    /// <summary>Grouping category for UI organization.</summary>
    /// <remarks>Defaults to <c>"General"</c>.</remarks>
    public string Category { get; set; } = "General";

    /// <summary>Explanation of what the command does.</summary>
    /// <remarks>Displayed as helper text for the user.</remarks>
    public string Description { get; set; } = string.Empty;

    /// <summary>Packet type byte used when framing this command.</summary>
    /// <remarks>Written into <see cref="FramingDefinition.PacketTypeField"/> for binary protocols.</remarks>
    public byte PacketType { get; set; }

    /// <summary>Hex command opcode placed at the start of the payload.</summary>
    /// <remarks>Prepended before parameter bytes when building a binary command.</remarks>
    public string? CommandCodeHex { get; set; }

    /// <summary>Optional pre-built raw wire bytes in hex (bypasses framing when set).</summary>
    /// <remarks>Sent verbatim over UART without adding sync headers or checksums.</remarks>
    public string? RawTemplateHex { get; set; }

    /// <summary>Optional ASCII/UTF-8 text command (used by text/AT protocols).</summary>
    /// <remarks>Takes precedence over binary framing when non-whitespace.</remarks>
    public string? TextCommand { get; set; }

    /// <summary>Structured input parameters accepted by this command.</summary>
    /// <remarks>Drives parameter input UI and validation.</remarks>
    public List<CommandParameterDefinition> Parameters { get; set; } = new();

    /// <summary>Default parameter bytes in hex when the caller does not pass custom parameters.</summary>
    /// <remarks>Used by <see cref="ProtocolFrameCodec.BuildCommand"/> whenever caller parameters are <c>null</c>.</remarks>
    public string DefaultParametersHex { get; set; } = string.Empty;

    /// <summary>Default optional data bytes in hex when the caller does not pass custom optional data.</summary>
    /// <remarks>Used by <see cref="ProtocolFrameCodec.BuildCommand"/> whenever caller optional data is <c>null</c>.</remarks>
    public string DefaultOptionalDataHex { get; set; } = string.Empty;

    /// <summary>Whether sending this command normally waits for a reply frame.</summary>
    /// <remarks>Defaults to <c>true</c>.</remarks>
    public bool AwaitResponse { get; set; } = true;

    /// <summary>Command-specific response timeout in milliseconds.</summary>
    /// <remarks>Defaults to <c>1000</c> ms.</remarks>
    public int TimeoutMs { get; set; } = 1000;

    /// <summary>Predefined parameter combinations exposed as quick presets in the UI.</summary>
    /// <remarks>Allows one-click invocation of common parameter sets.</remarks>
    public List<CommandPresetDefinition> Presets { get; set; } = new();

    /// <summary>Device family IDs permitted to execute this command (empty means all).</summary>
    /// <remarks>Empty list indicates universal support across all device families.</remarks>
    public List<string> SupportedFamilies { get; set; } = new();
}
