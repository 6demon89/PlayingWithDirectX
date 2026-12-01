// ============================================================================
// File: ProbeStepDefinition.cs
// Role: Describes one request/response step executed when probing a serial
//       device during startup identification.
//       Think of a ProbeStepDefinition like one "interview question" sent to the
//       dongle (either referencing an existing command ID, raw hex bytes, or a
//       plain text AT command), along with how to verify the reply and extract
//       metadata fields (such as firmware version or frequency).
// C# Keywords Used:
//   - public: Visible to probing logic and JSON deserializers.
//   - sealed: Prevents inheritance from this model class.
//   - string? / byte? / int? / PacketMatchCondition?: Nullable properties for
//     optional per-probe overrides and command payloads.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// A single request/response step executed during device identification probing.
/// </summary>
/// <remarks>
/// Contained inside <see cref="DeviceIdentificationDefinition.Probes"/>.
/// </remarks>
public sealed class ProbeStepDefinition
{
    /// <summary>Unique identifier for this probe step.</summary>
    /// <remarks>Used in diagnostic logs to report which probe succeeded or failed.</remarks>
    public string Id { get; set; } = string.Empty;

    /// <summary>Human-readable description of what this probe queries.</summary>
    /// <remarks>Explains the purpose of the step (e.g., "Read firmware version").</remarks>
    public string Description { get; set; } = string.Empty;

    /// <summary>Optional ID of a command in <see cref="ProtocolDefinition.Commands"/> to send as the probe.</summary>
    /// <remarks>When set, avoids duplicating command framing bytes inside the probe definition.</remarks>
    public string? CommandId { get; set; }

    /// <summary>Optional explicit packet type byte if building a framed binary probe directly.</summary>
    /// <remarks>Passed to <see cref="ProtocolFrameCodec.EncodeFrame"/> when <see cref="CommandId"/> is not used.</remarks>
    public byte? PacketType { get; set; }

    /// <summary>Optional hex payload bytes for direct framed probes.</summary>
    /// <remarks>Decoded from hex before framing.</remarks>
    public string? DataHex { get; set; }

    /// <summary>Optional hex secondary payload bytes for direct framed probes.</summary>
    /// <remarks>Decoded from hex and passed as optional payload bytes.</remarks>
    public string? OptionalDataHex { get; set; }

    /// <summary>Optional complete pre-encoded frame in hex, sent verbatim without extra framing.</summary>
    /// <remarks>Useful when a startup probe uses a fixed byte sequence outside normal framing.</remarks>
    public string? RawFrameHex { get; set; }

    /// <summary>Optional plain-text command (e.g., "ATI") for delimiter-based protocols.</summary>
    /// <remarks>Encoded as UTF-8 text (plus delimiter if configured) via <see cref="ProtocolFrameCodec.EncodeTextFrame"/>.</remarks>
    public string? TextCommand { get; set; }

    /// <summary>When <c>true</c>, failing this probe aborts device acceptance (if <c>RequireProbeSuccess</c> is enabled).</summary>
    /// <remarks>Optional probes (<c>false</c>) enrich metadata when available without rejecting the dongle if unsupported.</remarks>
    public bool Required { get; set; }

    /// <summary>Optional per-probe retry override; falls back to UART/options defaults when null.</summary>
    /// <remarks>Overrides <see cref="UartTransportDefinition.ProbeRetries"/> for this specific step.</remarks>
    public int? Retries { get; set; }

    /// <summary>Optional per-probe timeout override in milliseconds.</summary>
    /// <remarks>Overrides <see cref="UartTransportDefinition.ProbeTimeoutMs"/> for slow or fast commands.</remarks>
    public int? TimeoutMs { get; set; }

    /// <summary>Optional match criteria validating that the reply frame is the expected response.</summary>
    /// <remarks>Evaluated via <see cref="ProtocolPacketDecoder.MatchesCondition"/>.</remarks>
    public PacketMatchCondition? ExpectedResponse { get; set; }

    /// <summary>List of metadata fields to slice out of the probe's response frame.</summary>
    /// <remarks>Extracted via <see cref="ProtocolPacketDecoder.ExtractProbeFields"/>.</remarks>
    public List<PacketFieldDefinition> ExtractFields { get; set; } = new();
}
