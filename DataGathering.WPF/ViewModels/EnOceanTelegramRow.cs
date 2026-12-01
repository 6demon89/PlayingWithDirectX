// ============================================================================
// File: EnOceanTelegramRow.cs
// Role in WPF MVVM Architecture:
//   Defines EnOceanTelegramRow, representing a single row in the Live Feed
//   telegram table of the EnOcean Workbench. Packet capture metadata (timestamp,
//   raw hex bytes, RSSI) is immutable via "init" properties, while user-editable
//   interpretations (sender alias, EEP profile, decoded summary) use
//   [ObservableProperty] so assigning an alias or EEP updates rows live.
// C# keywords used:
//   - "public sealed partial class": visible to XAML DataGrid/ListView, cannot
//     be subclassed, and merged with CommunityToolkit.Mvvm generated code.
//   - "ObservableObject": base class raising INotifyPropertyChanged events.
//   - "init": property setter restricted to object initialization time.
//   - "[ObservableProperty]" & "[NotifyPropertyChangedFor]": auto-generates
//     notifying properties and refreshes dependent computed properties.
// ============================================================================

using CommunityToolkit.Mvvm.ComponentModel;
using DataGathering.Pipes;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Represents one row in the live EnOcean telegram feed table.
/// </summary>
/// <remarks>
/// Uses <c>init</c>-only properties for packet metadata that never changes after capture,
/// and <c>[ObservableProperty]</c> fields for metadata that can be updated later (like sender alias or EEP decoding).
/// </remarks>
public sealed partial class EnOceanTelegramRow : ObservableObject
{
    /// <summary>Local wall-clock timestamp when the telegram was captured or transmitted.</summary>
    public DateTime TimestampLocal { get; init; }
    /// <summary>Pre-formatted timestamp string shown in the feed's Time column.</summary>
    public string TimeDisplay { get; init; } = string.Empty;
    /// <summary>Traffic direction label: <c>"RX"</c> (received) or <c>"TX"</c> (transmitted).</summary>
    public string Direction { get; init; } = "RX";
    /// <summary>Returns <c>true</c> if this row represents a transmitted (TX) packet.</summary>
    public bool IsTx => string.Equals(Direction, "TX", StringComparison.OrdinalIgnoreCase);
    /// <summary>Serial number of the dongle that received or sent this packet.</summary>
    public string SerialNumber { get; init; } = string.Empty;
    /// <summary>Protocol name associated with the packet (defaults to <c>"ESP3"</c>).</summary>
    public string Protocol { get; init; } = "ESP3";
    /// <summary>Raw ESP3 packet type byte (for example, 0x01 for Radio ERP1 or 0x0A for Radio ERP2).</summary>
    public byte PacketType { get; init; }
    /// <summary>Human-readable label for the ESP3 packet type.</summary>
    public string PacketTypeName { get; init; } = string.Empty;
    /// <summary>Display string for the RORG (Radio Organization) byte, which identifies the EnOcean telegram type (F6, D5, A5, D2, etc.).</summary>
    public string RorgDisplay { get; init; } = string.Empty;
    /// <summary>Raw hexadecimal sender ID as extracted from the packet.</summary>
    public string SenderHex { get; init; } = string.Empty;
    /// <summary>Canonical 8-character uppercase hex Sender ID used as the key for 1-to-1 alias and EEP lookups.</summary>
    public string SenderNormalizedId { get; init; } = string.Empty;
    /// <summary>Destination radio ID in hex (<c>"FFFFFFFF"</c> indicates a broadcast telegram).</summary>
    public string DestinationHex { get; init; } = "FFFFFFFF";
    /// <summary>Nullable (<c>int?</c>) Received Signal Strength Indicator in dBm, or <c>null</c> if unavailable (e.g., TX frames).</summary>
    public int? RssiDbm { get; init; }
    /// <summary>Formatted RSSI string for table display (defaults to an em-dash <c>"—"</c> when unavailable).</summary>
    public string RssiDisplay { get; init; } = "—";
    /// <summary>Hexadecimal representation of the packet's payload data bytes.</summary>
    public string DataHex { get; init; } = string.Empty;
    /// <summary>Hexadecimal representation of the ESP3 optional data bytes (sub-telegram count, destination ID, dBm, security level).</summary>
    public string OptionalDataHex { get; init; } = string.Empty;
    /// <summary>Complete raw serial frame bytes formatted as hex for low-level inspection.</summary>
    public string RawFrameHex { get; init; } = string.Empty;
    /// <summary>Indicates whether this telegram is an EnOcean teach-in frame (used to pair devices and advertise EEP profiles).</summary>
    public bool IsTeachIn { get; init; }

    /// <summary>
    /// User-assigned friendly name (alias) for this row's sender.
    /// Updating it automatically notifies the UI to refresh <see cref="HasSenderAlias"/> and <see cref="SenderDisplay"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSenderAlias))]
    [NotifyPropertyChangedFor(nameof(SenderDisplay))]
    private string _senderAlias = string.Empty;

    /// <summary>Assigned EnOcean Equipment Profile (EEP) identifier, e.g., <c>"A5-02-05"</c> (backing field for <c>ProfileId</c>).</summary>
    [ObservableProperty] private string _profileId = string.Empty;
    /// <summary>Human-readable title of the assigned EEP profile (backing field for <c>ProfileTitle</c>).</summary>
    [ObservableProperty] private string _profileTitle = string.Empty;
    /// <summary>Short single-line summary of decoded sensor values or raw payload (backing field for <c>Summary</c>).</summary>
    [ObservableProperty] private string _summary = string.Empty;

    /// <summary>List of individual decoded physical fields (e.g., Temperature, Humidity, Rocker Button) for the packet inspector pane.</summary>
    public List<EepFieldDto> DecodedFields { get; set; } = new();

    /// <summary>Returns <c>true</c> when a non-empty user alias is assigned to this sender.</summary>
    public bool HasSenderAlias => !string.IsNullOrWhiteSpace(SenderAlias);
    /// <summary>Returns the friendly <see cref="SenderAlias"/> if present; otherwise falls back to the raw <see cref="SenderHex"/> ID.</summary>
    public string SenderDisplay => HasSenderAlias ? SenderAlias : SenderHex;
}
