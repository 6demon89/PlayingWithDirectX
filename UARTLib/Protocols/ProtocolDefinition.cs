// ============================================================================
// File: ProtocolDefinition.cs
// Role: Root data-model class representing an entire `.protocol.json` file.
//       Think of a `.protocol.json` file like a "driver blueprint" or "recipe book"
//       for a USB serial device: instead of hardcoding one hardware protocol in C#,
//       System.Text.Json loads the JSON file into a ProtocolDefinition object
//       describing compatible USB chips, UART port settings, byte framing,
//       startup probes, sendable commands, and packet decoders.
// C# Keywords Used:
//   - public: Visible to other assemblies (such as the UI or test projects).
//   - sealed: Prevents other classes from inheriting from this class, giving a
//             small JIT optimization and keeping the JSON data model predictable.
//   - class: Reference type stored on the managed heap and populated by JSON.
//   - get / set: Auto-property accessors allowing both reading and JSON binding.
//   - new(): Target-typed constructor call creating an empty list or dictionary.
//   - =>: Expression-bodied member shorthand for single-expression methods.
//   - string?: Nullable reference type indicating the method may accept or return null.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Root JSON-serializable definition describing supported FTDI hardware, UART transport,
/// wire framing, device identification/probing, user-sendable commands, and packet definitions.
/// </summary>
/// <remarks>
/// Declared <c>sealed</c> so other classes cannot inherit from it (a small performance and safety guarantee).
/// Each property maps directly to a top-level field in a <c>.protocol.json</c> file.
/// </remarks>
public sealed class ProtocolDefinition
{
    /// <summary>Version of the protocol JSON schema itself (currently "1.0").</summary>
    /// <remarks>Used by <see cref="ProtocolDefinitionLoader"/> or diagnostics to verify schema compatibility.</remarks>
    public string SchemaVersion { get; set; } = "1.0";

    /// <summary>Unique machine-readable identifier for this protocol profile (e.g., "enocean-dolphin-esp3").</summary>
    /// <remarks>Stamped onto emitted <see cref="ProtocolFrame"/> and <see cref="DecodedProtocolPacket"/> instances.</remarks>
    public string Id { get; set; } = string.Empty;

    /// <summary>Human-friendly display name shown in the UI.</summary>
    /// <remarks>Displayed in protocol selectors and packet decoder summaries.</remarks>
    public string Name { get; set; } = string.Empty;

    /// <summary>Semantic version of this protocol profile.</summary>
    /// <remarks>Defaults to <c>"1.0.0"</c> when omitted from JSON.</remarks>
    public string Version { get; set; } = "1.0.0";

    /// <summary>Hardware/protocol vendor name.</summary>
    /// <remarks>Informational metadata describing the manufacturer or standards body.</remarks>
    public string Vendor { get; set; } = string.Empty;

    /// <summary>Short summary explaining what devices use this protocol.</summary>
    /// <remarks>Displayed as helper text in UI tooltips or profile lists.</remarks>
    public string Description { get; set; } = string.Empty;

    /// <summary>Capability keywords (e.g., "esp3", "erp1", "erp2") that enable specialized decoder features.</summary>
    /// <remarks>Checked via <see cref="HasTag"/> to opt into protocol-specific decoding such as EnOcean EEP.</remarks>
    public List<string> Tags { get; set; } = new();

    /// <summary>Rules specifying which FTDI USB chips/VIDs/PIDs are compatible with this protocol.</summary>
    /// <remarks>Evaluated during USB device discovery before opening a port.</remarks>
    public HardwareIdentificationDefinition Hardware { get; set; } = new();

    /// <summary>UART serial port parameters and wire framing/checksum rules.</summary>
    /// <remarks>Combines electrical port settings (<c>Uart</c>) with byte-stream framing (<c>Framing</c>).</remarks>
    public CommunicationProtocolDefinition Communication { get; set; } = new();

    /// <summary>Named key-value translation tables (e.g., mapping hex codes like "0x00" to "RET_OK").</summary>
    /// <remarks>Uses <see cref="StringComparer.OrdinalIgnoreCase"/> so table names match regardless of letter casing.</remarks>
    public Dictionary<string, Dictionary<string, string>> Lookups { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Startup probe sequence used to verify and classify a newly opened USB dongle.</summary>
    /// <remarks>Defines handshake commands sent when connecting to confirm the attached device speaks this protocol.</remarks>
    public DeviceIdentificationDefinition Identification { get; set; } = new();

    /// <summary>User-sendable commands defined by the protocol JSON.</summary>
    /// <remarks>Populates command pickers and supplies templates for <see cref="ProtocolFrameCodec.BuildCommand"/>.</remarks>
    public List<ProtocolCommandDefinition> Commands { get; set; } = new();

    /// <summary>Incoming/outgoing packet matching and field extraction rules.</summary>
    /// <remarks>Evaluated in descending priority order by <see cref="ProtocolPacketDecoder"/>.</remarks>
    public List<PacketDefinition> Packets { get; set; } = new();

    /// <summary>Optional sub-profile examples (such as RORG-specific payloads) for documentation or testing.</summary>
    /// <remarks>Stores reference payloads and field definitions for protocol sub-variants.</remarks>
    public List<SubProfileDefinition> SubProfiles { get; set; } = new();

    /// <summary>
    /// Checks whether <see cref="Tags"/> contains <paramref name="tag"/> (case-insensitive).
    /// </summary>
    /// <remarks>
    /// Uses expression-body syntax (<c>=&gt;</c>) as shorthand for a single-return method.
    /// </remarks>
    /// <param name="tag">Tag name to look for.</param>
    /// <returns><c>true</c> if the tag is present; otherwise <c>false</c>.</returns>
    public bool HasTag(string tag) =>
        !string.IsNullOrWhiteSpace(tag) &&
        Tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Finds a command in <see cref="Commands"/> matching either its <c>Id</c> or <c>Name</c> (case-insensitive).
    /// </summary>
    /// <remarks>
    /// Returns <c>null</c> (<c>ProtocolCommandDefinition?</c>) if <paramref name="commandIdOrName"/> is blank or not found.
    /// </remarks>
    /// <param name="commandIdOrName">Command ID or display name.</param>
    /// <returns>The matching command definition, or <c>null</c>.</returns>
    public ProtocolCommandDefinition? FindCommand(string? commandIdOrName)
    {
        // Guard clause: blank input cannot match any command.
        if (string.IsNullOrWhiteSpace(commandIdOrName))
            return null;

        // FirstOrDefault returns the first item satisfying the lambda predicate, or null if none match.
        return Commands.FirstOrDefault(c =>
            string.Equals(c.Id, commandIdOrName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Name, commandIdOrName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Looks up a human-readable label in <see cref="Lookups"/> by table name and key,
    /// tolerating case differences and leading zeros (so "0x01" and "0x1" or "1" can still match).
    /// </summary>
    /// <remarks>
    /// Performs a fast dictionary lookup first and falls back to trimming whitespace and leading zeros when needed.
    /// </remarks>
    /// <param name="tableName">Name of the lookup table in JSON (e.g., "returnCodes").</param>
    /// <param name="key">Raw code or string key to translate.</param>
    /// <returns>The mapped display string, or <c>null</c> if missing.</returns>
    public string? LookupValue(string? tableName, string? key)
    {
        // Guard clause: require both a table name and a key.
        if (string.IsNullOrWhiteSpace(tableName) || string.IsNullOrWhiteSpace(key))
            return null;

        // TryGetValue retrieves the dictionary without throwing if the table name doesn't exist.
        if (!Lookups.TryGetValue(tableName, out var table))
            return null;

        // Fast exact match (respecting the dictionary's comparer).
        if (table.TryGetValue(key, out var val))
            return val;

        // Fallback scan: strip whitespace and leading '0's so keys like "01" and "1" still match.
        string normalized = key.Trim().TrimStart('0').ToUpperInvariant();
        foreach (var kv in table)
        {
            if (string.Equals(kv.Key.Trim().ToUpperInvariant(), key.Trim().ToUpperInvariant(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kv.Key.Trim().TrimStart('0').ToUpperInvariant(), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return kv.Value;
            }
        }

        // Return null when no entry in the lookup table matches the requested key.
        return null;
    }
}

