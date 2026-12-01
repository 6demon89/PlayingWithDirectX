// ============================================================================
// File: DeviceFamilyRule.cs
// Role: Declarative classification rule that matches extracted probe metadata
//       and FTDI chip details to a named device family (for example, USB 300
//       vs. USB 500 or generic serial adapter).
//       Think of this like a sorting rule: "if the description contains 'USB 300'
//       and the frequency contains '868', classify it as family X and unlock
//       these supported protocols and UI command categories."
// C# Keywords Used:
//   - public: Visible to device classification services and JSON deserializers.
//   - sealed: Prevents inheritance from this rule model.
//   - string?: Nullable exact-match filter string.
//   - new(): Initializes string filter lists as empty lists by default.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Rule matching extracted device metadata and FTDI details to a named device family.
/// </summary>
/// <remarks>
/// Evaluated in order from <see cref="DeviceIdentificationDefinition.DeviceFamilies"/>.
/// </remarks>
public sealed class DeviceFamilyRule
{
    /// <summary>Family identifier (can match an <see cref="EnOceanDeviceFamily"/> enum name).</summary>
    /// <remarks>Assigned to the identified device when all conditions on this rule match.</remarks>
    public string FamilyId { get; set; } = string.Empty;

    /// <summary>Human-friendly family label.</summary>
    /// <remarks>Displayed in UI device summary panels.</remarks>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Description of this device family.</summary>
    /// <remarks>Provides additional context about the hardware model or capabilities.</remarks>
    public string Description { get; set; } = string.Empty;

    /// <summary>Any substring that must appear in the combined AppDescription + FtdiDescription text.</summary>
    /// <remarks>Empty list skips this check.</remarks>
    public List<string> CombinedTextContainsAny { get; set; } = new();

    /// <summary>Any substring that must appear in the extracted radio frequency string.</summary>
    /// <remarks>Empty list skips frequency filtering.</remarks>
    public List<string> FrequencyContainsAny { get; set; } = new();

    /// <summary>Exact protocol string match required (case-insensitive).</summary>
    /// <remarks>Null or empty skips protocol-name filtering.</remarks>
    public string? ProtocolEquals { get; set; }

    /// <summary>Allowed FTDI chip types for this family.</summary>
    /// <remarks>Empty list allows any FTDI chip type.</remarks>
    public List<string> FtdiChipIn { get; set; } = new();

    /// <summary>If <c>true</c>, the device must have a non-empty <c>AppDescription</c> to match.</summary>
    /// <remarks>Prevents generic un-probed dongles from matching firmware-specific rules.</remarks>
    public bool RequireNonEmptyAppDescription { get; set; }

    /// <summary>Communication protocols supported by devices in this family.</summary>
    /// <remarks>Advertised to callers inspecting device capabilities.</remarks>
    public List<string> SupportedProtocols { get; set; } = new();

    /// <summary>UI command categories applicable to devices in this family.</summary>
    /// <remarks>Used to filter or group sendable commands in the UI.</remarks>
    public List<string> SupportedCommandCategories { get; set; } = new();
}
