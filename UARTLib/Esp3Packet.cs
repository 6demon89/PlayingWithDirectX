// ============================================================================
// File: Esp3Packet.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the core Esp3Packet data model representing one EnOcean Serial
//   Protocol 3 (ESP3) packet exchanged with an EnOcean transceiver over UART.
//   Think of Esp3Packet as an "addressed envelope" holding the packet type
//   (radio telegram, command, or response), main payload bytes, optional
//   metadata bytes, and automatically extracted Sender ID and Status fields.
//
// C# Keywords Used Here:
//   - "public class": A reference-type data model instantiated per packet.
//   - "private byte[] _data": A backing field so the Data property setter can
//     run extra logic (extracting Status and Sender) whenever Data changes.
//   - "Esp3ReturnCode?": A nullable enum that holds null when not applicable.
//   - "=>": Expression-bodied property or method returning a single expression.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Represents a single EnOcean Serial Protocol 3 (ESP3) packet exchanged with an EnOcean transceiver over UART.
/// </summary>
/// <remarks>
/// Assigning <see cref="Data"/> automatically updates <see cref="Status"/> and <see cref="Sender"/>
/// for ERP1-style payloads. Call <see cref="ToBytes"/> to serialize this packet via <see cref="Esp3Codec"/>.
/// </remarks>
public class Esp3Packet
{
    /// <summary>Gets or sets the raw 1-byte ESP3 PacketType (for example, <c>0x01</c> = ERP1, <c>0x02</c> = Response).</summary>
    public byte PacketType { get; set; }

    /// <summary>Gets <see cref="PacketType"/> cast to the strongly-typed <see cref="Esp3PacketType"/> enum.</summary>
    public Esp3PacketType KnownPacketType => (Esp3PacketType)PacketType;

    // Backing field for the Data property so setting Data can also extract Status and Sender automatically.
    private byte[] _data = Array.Empty<byte>();

    /// <summary>
    /// Gets or sets the main packet payload bytes.
    /// Setting this property automatically updates <see cref="Status"/> and <see cref="Sender"/> for ERP1-style layouts.
    /// </summary>
    public byte[] Data
    {
        get => _data;
        set
        {
            // Never allow _data to become null; fall back to an empty array.
            _data = value ?? Array.Empty<byte>();
            if (_data.Length >= 5)
            {
                // In ERP1 packets, the last byte is Status and the 4 bytes before it are the Sender ID.
                Status = _data[^1];
                Sender = _data.Skip(_data.Length - 5).Take(4).ToArray();
            }
            else
            {
                // For short payloads (such as Response packets), use the trailing byte as Status if present and reset Sender to broadcast.
                Status = _data.Length > 0 ? _data[^1] : (byte)0;
                Sender = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF };
            }
        }
    }

    /// <summary>Gets or sets the ESP3 OptionalData bytes (such as destination ID, sub-telegram count, and RSSI dBm).</summary>
    public byte[] OptionalData { get; set; } = Array.Empty<byte>();

    /// <summary>Gets or sets the 4-byte Sender ID extracted from <see cref="Data"/> (defaults to <c>FF-FF-FF-FF</c>).</summary>
    public byte[] Sender { get; set; } = { 0xFF, 0xFF, 0xFF, 0xFF };

    /// <summary>Gets <see cref="Sender"/> packed into a 32-bit unsigned integer.</summary>
    public uint ReadSender => ConverterHelper.ConvertBytesToUint(Sender);

    /// <summary>Gets or sets the trailing status byte from <see cref="Data"/>.</summary>
    public byte Status { get; set; }

    /// <summary>Gets a value indicating whether this packet is an ESP3 <see cref="Esp3PacketType.Response"/> (<c>0x02</c>).</summary>
    public bool IsResponse => PacketType == (byte)Esp3PacketType.Response;

    /// <summary>
    /// Gets the <see cref="Esp3ReturnCode"/> if this packet is a non-empty Response packet; otherwise <c>null</c>.
    /// </summary>
    // C# note: "Esp3ReturnCode?" is a nullable enum; it holds null when the packet is not a Response.
    public Esp3ReturnCode? ReturnCode =>
        IsResponse && _data.Length > 0 ? (Esp3ReturnCode)_data[0] : null;

    /// <summary>
    /// Serializes this packet into a framed ESP3 byte array ready for serial transmission.
    /// </summary>
    /// <returns>The complete framed ESP3 byte array.</returns>
    public byte[] ToBytes() => Esp3Codec.BuildFrame(this);

    /// <summary>
    /// Formats a readable summary of the packet, attempting quick EEP decoding for A5/D2 radio packets
    /// and falling back to raw hex fields otherwise.
    /// </summary>
    /// <returns>A formatted text representation of the packet.</returns>
    public override string ToString()
    {
        try
        {
            // Attempt quick profile decoding when the packet is an ERP1 radio telegram with a known A5 or D2 RORG.
            if (PacketType == (byte)Esp3PacketType.RadioErp1 && Data.Length > 0)
            {
                if (Data[0] == 0xA5)
                    return A50703Telegram.Parse(Data, OptionalData).ToString();
                if (Data[0] == 0xD2)
                    return D21441SensorStatus.Parse(Data).ToString();
            }
        }
        catch
        {
            // Fall through to generic representation when payload doesn't match specific EEP profile.
        }

        // Default raw hex summary showing packet type, Data, OptionalData, and Sender ID.
        return $"Type:{PacketType}\t Data:{BitConverter.ToString(Data)}\t Optional:{BitConverter.ToString(OptionalData)}\tSender:{Convert.ToHexString(Sender)}";
    }
}

