// ============================================================================
// File: CommunicationProtocolDefinition.cs
// Role: Container model grouping the physical serial port settings (UART) and
//       the logical byte-stream framing rules for a `.protocol.json` profile.
//       Think of `Uart` as "how fast and in what electrical shape bits travel
//       over the wire" and `Framing` as "how those raw bytes are grouped into
//       start/header/payload/checksum packets".
// C# Keywords Used:
//   - public: Accessible across assemblies for JSON loading and codec setup.
//   - sealed: Marks the class as non-inheritable.
//   - class: Reference type holding nested configuration objects.
//   - new(): Initializes child objects with defaults even if omitted from JSON.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Groups the physical UART serial parameters and the logical wire framing rules for a protocol.
/// </summary>
/// <remarks>
/// Maps to the <c>communication</c> section of a <c>.protocol.json</c> file.
/// </remarks>
public sealed class CommunicationProtocolDefinition
{
    /// <summary>Electrical/serial settings (baud rate, data bits, stop bits, parity, timeouts).</summary>
    /// <remarks>Defaults to standard 57600 8N1 settings via <see cref="UartTransportDefinition"/>.</remarks>
    public UartTransportDefinition Uart { get; set; } = new();

    /// <summary>Byte-stream framing, length fields, and checksum configuration.</summary>
    /// <remarks>Defaults to <see cref="ProtocolFramingMode.SyncLengthCrc"/> rules via <see cref="FramingDefinition"/>.</remarks>
    public FramingDefinition Framing { get; set; } = new();
}
