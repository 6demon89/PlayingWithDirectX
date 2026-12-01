// ============================================================================
// File: EnOceanTelemetrySample.cs
// Purpose: Represents the complete decoded snapshot of one EnOcean ESP3 radio
//          telegram (timestamps, dongle serial, sender ID, signal RSSI, raw hex,
//          EEP profile, and extracted metric points) shared between the live
//          feed and historical/live charts.
// C# keywords used:
//   - "public sealed class": a reference type visible everywhere that cannot be
//     inherited from by other classes.
//   - "init": a property setter that can ONLY be assigned while constructing
//     the object (immutable afterward).
//   - "set": a normal mutable setter used on properties that may be re-decoded
//     later when the user assigns a different EEP profile.
//   - "int?": nullable integer (RSSI may be missing on transmitted TX frames).
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Complete decoded representation of one EnOcean ESP3 radio telegram, used in both the live feed and charts.
/// </summary>
/// <remarks>
/// Properties with <c>init</c> can only be set when creating the object; properties with <c>set</c>
/// (such as <see cref="ProfileId"/> or <see cref="Metrics"/>) can be updated later if the user
/// assigns a different EEP profile to the sender.
/// </remarks>
public sealed class EnOceanTelemetrySample
{
    /// <summary>Gets or initializes the UTC timestamp when the telegram was received or transmitted.</summary>
    public DateTime TimestampUtc { get; init; }

    /// <summary>Gets or initializes the local-time timestamp for UI display.</summary>
    public DateTime TimestampLocal { get; init; }

    /// <summary>Gets or initializes the timestamp in Unix epoch seconds for chart X-axis plotting.</summary>
    public double UnixSeconds { get; init; }

    /// <summary>Gets or initializes the serial number of the dongle that handled this frame.</summary>
    public string SerialNumber { get; init; } = string.Empty;

    /// <summary>Gets or initializes the normalized EnOcean sender/destination radio ID.</summary>
    public string SenderId { get; init; } = string.Empty;

    /// <summary>Gets or initializes the packet direction ("RX" for received, "TX" for transmitted).</summary>
    public string Direction { get; init; } = "RX";

    /// <summary>Gets or initializes the wire protocol name (defaults to "ESP3").</summary>
    public string Protocol { get; init; } = "ESP3";

    /// <summary>Gets or initializes the EnOcean RORG (Radio Telegram Type) display label (e.g., "4BS", "RPS").</summary>
    public string RorgDisplay { get; init; } = string.Empty;

    /// <summary>Gets or sets the matched EEP profile ID used to decode this telegram (e.g., "A5-02-05").</summary>
    public string ProfileId { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable title of the matched EEP profile.</summary>
    public string ProfileTitle { get; set; } = string.Empty;

    /// <summary>Gets or initializes the signal strength in dBm, or <c>null</c> if unavailable (e.g., TX frames).</summary>
    public int? RssiDbm { get; init; }

    /// <summary>Gets or sets a short human-readable summary of the decoded payload.</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>Gets or initializes the full raw ESP3 frame formatted as a hexadecimal string.</summary>
    public string RawFrameHex { get; init; } = string.Empty;

    /// <summary>Gets or initializes whether this sample was loaded from historical storage rather than live radio.</summary>
    public bool IsStoredHistory { get; init; }

    /// <summary>Gets or sets the collection of individual decoded metric points extracted from this telegram.</summary>
    public IReadOnlyList<EnOceanMetricPoint> Metrics { get; set; } = Array.Empty<EnOceanMetricPoint>();
}
