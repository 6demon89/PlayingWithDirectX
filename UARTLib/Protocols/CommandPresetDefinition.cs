// ============================================================================
// File: CommandPresetDefinition.cs
// Role: Represents a named, pre-filled argument shortcut for a
//       ProtocolCommandDefinition. Think of a preset like a "saved speed-dial
//       button" for complex hex commands so users can click a named option
//       (e.g., "Enable Repeater Level 1") instead of typing raw hex bytes.
// C# Keywords Used:
//   - public: Visible to UI command views and JSON deserializers.
//   - sealed: Prevents inheritance from this data model.
//   - string.Empty: Default empty string preventing null reference issues.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Named preset supplying pre-filled hex arguments for a <see cref="ProtocolCommandDefinition"/>.
/// </summary>
/// <remarks>
/// Stored in <see cref="ProtocolCommandDefinition.Presets"/>.
/// </remarks>
public sealed class CommandPresetDefinition
{
    /// <summary>Preset display name.</summary>
    /// <remarks>Shown as the selectable preset label in the UI.</remarks>
    public string Name { get; set; } = string.Empty;

    /// <summary>Short explanation of what the preset configures.</summary>
    /// <remarks>Helps users understand the effect of selecting this preset.</remarks>
    public string Description { get; set; } = string.Empty;

    /// <summary>Hex parameter bytes for this preset.</summary>
    /// <remarks>Placed in the command's primary payload after any opcode bytes.</remarks>
    public string ParametersHex { get; set; } = string.Empty;

    /// <summary>Hex optional data bytes for this preset.</summary>
    /// <remarks>Placed in the optional secondary payload buffer when transmitting.</remarks>
    public string OptionalDataHex { get; set; } = string.Empty;
}
