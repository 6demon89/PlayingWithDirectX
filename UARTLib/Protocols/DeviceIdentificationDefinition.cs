// ============================================================================
// File: DeviceIdentificationDefinition.cs
// Role: JSON-mapped startup handshake and classification plan for newly opened
//       serial devices. Think of this like a "receptionist checklist": when a
//       USB dongle is plugged in, the app runs the listed Probes to ask the
//       hardware who it is, fills in any missing Defaults, formats a friendly
//       name via AppNameTemplate, and classifies it using DeviceFamilies.
// C# Keywords Used:
//   - public: Visible to device-probing services and JSON deserializers.
//   - sealed: Prevents inheritance from this data model.
//   - new(): Initializes collections and dictionaries with safe defaults.
//   - StringComparer.OrdinalIgnoreCase: Makes dictionary keys case-insensitive.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Defines how a connected serial device is probed, verified, named, and classified into a device family.
/// </summary>
/// <remarks>
/// Maps to the <c>identification</c> section of a <c>.protocol.json</c> file.
/// </remarks>
public sealed class DeviceIdentificationDefinition
{
    /// <summary>If <c>true</c>, any probe marked <c>Required</c> must succeed or the device is rejected.</summary>
    /// <remarks>Set to <c>false</c> for passive monitors or devices that do not reply to startup queries.</remarks>
    public bool RequireProbeSuccess { get; set; } = true;

    /// <summary>Ordered list of probe commands sent when opening the port.</summary>
    /// <remarks>Executed sequentially to gather version, chip ID, frequency, and description metadata.</remarks>
    public List<ProbeStepDefinition> Probes { get; set; } = new();

    /// <summary>Fallback metadata key-value pairs applied if a probe did not extract a value.</summary>
    /// <remarks>Uses <see cref="StringComparer.OrdinalIgnoreCase"/> for case-insensitive metadata keys.</remarks>
    public Dictionary<string, string> Defaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Placeholder template (e.g., "{AppDescription} {Frequency} {Protocol}") used to build <c>AppName</c>.</summary>
    /// <remarks>Substitutes extracted metadata fields to produce a readable device title in the UI.</remarks>
    public string AppNameTemplate { get; set; } = "{AppDescription} {Frequency} {Protocol}";

    /// <summary>Classification rules checked in order to map extracted metadata to a device family.</summary>
    /// <remarks>The first matching <see cref="DeviceFamilyRule"/> determines the device's family and UI capabilities.</remarks>
    public List<DeviceFamilyRule> DeviceFamilies { get; set; } = new();
}
