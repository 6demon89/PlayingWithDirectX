// ============================================================================
// File: ProtocolFrame.cs
// Role: Immutable-style data container representing a single parsed or encoded
//       serial wire frame produced by ProtocolStreamParser or built for
//       transmission by ProtocolFrameCodec.
//       Think of a ProtocolFrame like a "sealed postal envelope" after the
//       framing wrapper has been opened: it carries the PacketType badge, main
//       Data payload, secondary OptionalData, exact RawFrame wire bytes, a UTC
//       timestamp, and whether it counts as a command response.
// C# Keywords Used:
//   - public: Visible to decoders, sniffer events, and protocol callers.
//   - sealed: Prevents inheritance from this frame container class.
//   - init: Property accessor that allows setting values only during object
//           initialization (`new ProtocolFrame { ... }`), making the frame
//           effectively read-only afterward.
//   - Array.Empty&lt;byte&gt;(): Reuses a shared zero-length array without allocating.
//   - =>: Expression-bodied method returning a converted Esp3Packet.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Protocol-neutral frame emitted or transmitted by <see cref="ProtocolFrameCodec"/> and <see cref="ProtocolStreamParser"/>.
/// </summary>
/// <remarks>
/// Uses <c>init</c>-only properties so fields can be set during object creation and remain read-only afterward.
/// </remarks>
public sealed class ProtocolFrame
{
    /// <summary>Identifier of the protocol that produced or owns this frame.</summary>
    /// <remarks>Matches <see cref="ProtocolDefinition.Id"/>.</remarks>
    public string ProtocolId { get; init; } = string.Empty;

    /// <summary>Numeric packet type byte extracted from the header (0 for delimiter/fixed/raw modes).</summary>
    /// <remarks>Used to distinguish command requests, command responses, and radio telegrams.</remarks>
    public byte PacketType { get; init; }

    /// <summary>Primary payload bytes.</summary>
    /// <remarks>Defaults to <see cref="Array.Empty{T}"/> when the frame has no primary payload.</remarks>
    public byte[] Data { get; init; } = Array.Empty<byte>();

    /// <summary>Secondary/optional payload bytes (e.g., EnOcean ESP3 RSSI/sub-tel metadata).</summary>
    /// <remarks>Defaults to <see cref="Array.Empty{T}"/> for protocols without a secondary payload section.</remarks>
    public byte[] OptionalData { get; init; } = Array.Empty<byte>();

    /// <summary>Exact raw bytes as seen on the UART wire (sync, header, payloads, delimiters, CRCs).</summary>
    /// <remarks>Preserved verbatim for hex logging, debugging, and <c>raw</c>-source field slicing.</remarks>
    public byte[] RawFrame { get; init; } = Array.Empty<byte>();

    /// <summary>UTC timestamp when the frame was emitted.</summary>
    /// <remarks>Initialized to <see cref="DateTime.UtcNow"/> when constructed.</remarks>
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;

    /// <summary>True when framing rules classify this frame as a command response.</summary>
    /// <remarks>Determined by <see cref="FramingDefinition.ResponseMatchMode"/> and <see cref="FramingDefinition.ResponsePacketType"/>.</remarks>
    public bool IsResponse { get; init; }

    /// <summary>
    /// Converts this generic <see cref="ProtocolFrame"/> into an EnOcean <see cref="Esp3Packet"/> structure.
    /// </summary>
    /// <remarks>
    /// Used when delegating EnOcean ERP1/ERP2 radio frames to <see cref="EepRegistry"/>.
    /// </remarks>
    /// <returns>An <see cref="Esp3Packet"/> sharing the packet type, data, and optional data.</returns>
    public Esp3Packet ToEsp3Packet() => new()
    {
        PacketType = PacketType,
        Data = Data,
        OptionalData = OptionalData
    };
}
