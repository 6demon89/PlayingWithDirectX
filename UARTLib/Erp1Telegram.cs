// ============================================================================
// File: Erp1Telegram.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the Erp1Telegram class for parsing and building EnOcean Radio
//   Protocol 1 (ERP1) telegrams (classic 868/902/315 MHz radio format carried
//   inside ESP3 PacketType 0x01 frames).
//
// Everyday Analogy:
//   An ERP1 radio frame is like a standard postal parcel: it starts with a
//   1-byte category stamp (RORG), followed by the sensor payload bytes, a
//   4-byte return address (SenderId), and a 1-byte delivery status stamp
//   (Status)—plus an optional packing slip (ESP3 OptionalData) noting signal
//   strength (RSSI) and destination address. Erp1Telegram unpacks and repacks
//   that parcel cleanly.
//
// C# Language Notes for Beginners:
//   - "public sealed class": Cannot be inherited from.
//   - "{ get; init; }": Init-only properties that lock after object creation.
//   - "data[^1]": The index-from-end operator (^) reads the final byte.
//   - "Buffer.BlockCopy": Fast low-level byte array copy between buffers.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Parsed or constructed EnOcean ERP1 radio telegram (ESP3 PacketType = 0x01).
/// </summary>
/// <remarks>
/// C# note: <c>sealed</c> prevents subclassing, and <c>init</c> properties can only be assigned
/// when constructing the object (making the telegram immutable afterward).
/// </remarks>
public sealed class Erp1Telegram
{
    /// <summary>Gets the RORG identifier specifying the telegram category (RPS, 1BS, 4BS, VLD, UTE, etc.).</summary>
    public EnOceanRorg Rorg { get; init; }

    /// <summary>Gets the sensor/actuator payload bytes sitting between RORG and SenderId.</summary>
    public byte[] Payload { get; init; } = Array.Empty<byte>();

    /// <summary>Gets the 4-byte hardware radio ID of the transmitting EnOcean device.</summary>
    public byte[] SenderId { get; init; } = new byte[4];

    /// <summary>Gets the ERP1 Status byte containing repeater hop count and RPS T21/NU flags.</summary>
    public byte Status { get; init; }

    /// <summary>Gets the sub-telegram count from ESP3 OptionalData (defaults to 3 when transmitting).</summary>
    public byte SubTelNum { get; init; } = 3;

    /// <summary>Gets the 4-byte destination address (<c>FF-FF-FF-FF</c> means broadcast to all listeners).</summary>
    public byte[] DestinationId { get; init; } = { 0xFF, 0xFF, 0xFF, 0xFF };

    /// <summary>Gets the Received Signal Strength Indicator in dBm (negative value; <c>null</c> if unavailable).</summary>
    public int? RssiDbm { get; init; }

    /// <summary>Gets the security level byte from ESP3 OptionalData (0 = unencrypted).</summary>
    public byte SecurityLevel { get; init; }

    /// <summary>Gets <see cref="SenderId"/> formatted as an uppercase hexadecimal string (e.g., "01A2B3C4").</summary>
    public string SenderHex => Convert.ToHexString(SenderId);

    /// <summary>Gets <see cref="DestinationId"/> formatted as an uppercase hexadecimal string.</summary>
    public string DestinationHex => Convert.ToHexString(DestinationId);

    /// <summary>Gets the repeater hop count stored in the lower 4 bits (<c>0x0F</c>) of <see cref="Status"/>.</summary>
    public int RepeaterCount => Status & 0x0F;

    /// <summary>Gets a value indicating whether the RPS T21 flag (bit 5, <c>0x20</c>) is set in <see cref="Status"/>.</summary>
    public bool IsT21 => (Status & 0x20) != 0;

    /// <summary>Gets a value indicating whether the RPS NU ("Normal/Unassigned") flag (bit 4, <c>0x10</c>) is set in <see cref="Status"/>.</summary>
    public bool IsNu => (Status & 0x10) != 0;

    /// <summary>
    /// Attempts to parse an <see cref="Esp3Packet"/> as an ERP1 radio telegram (PacketType <c>0x01</c>).
    /// </summary>
    /// <remarks>
    /// Validates that <paramref name="packet"/> has type <see cref="Esp3PacketType.RadioErp1"/> and at least
    /// 7 data bytes (<c>RORG(1) + Payload(&gt;=1) + SenderId(4) + Status(1)</c>), then extracts both Data and
    /// optional RSSI/destination metadata.
    /// </remarks>
    /// <param name="packet">The raw ESP3 packet received from the dongle.</param>
    /// <param name="telegram">Receives the parsed <see cref="Erp1Telegram"/> on success, or <c>null</c> on failure.</param>
    /// <returns><c>true</c> if <paramref name="packet"/> is a valid ERP1 packet; otherwise <c>false</c>.</returns>
    public static bool TryParse(Esp3Packet packet, out Erp1Telegram? telegram)
    {
        // Initialize out parameter before early-return checks.
        telegram = null;

        // Minimum ERP1 Data is 7 bytes: RORG(1) + Payload(>=1) + SenderId(4) + Status(1).
        if (packet is null || packet.PacketType != (byte)Esp3PacketType.RadioErp1 || packet.Data.Length < 7)
            return false;

        var data = packet.Data;

        // Byte 0 is the RORG identifier.
        var rorg = (EnOceanRorg)data[0];

        // Everything between byte 0 (RORG) and the trailing 5 bytes (4-byte SenderId + 1-byte Status) is payload.
        int payloadLen = data.Length - 6; // minus RORG(1), Sender(4), Status(1)
        var payload = new byte[payloadLen];
        if (payloadLen > 0)
            Buffer.BlockCopy(data, 1, payload, 0, payloadLen);

        // Copy the 4-byte SenderId immediately preceding the final Status byte.
        var sender = new byte[4];
        Buffer.BlockCopy(data, data.Length - 5, sender, 0, 4);

        // C# note: data[^1] uses the index-from-end operator (^) to read the very last byte.
        byte status = data[^1];

        // Prepare defaults in case OptionalData is absent or shorter than 7 bytes.
        byte subTel = 0;
        var dest = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF };
        int? rssi = null;
        byte secLevel = 0;

        // ESP3 ERP1 OptionalData layout: [SubTelNum(1)][DestinationId(4)][dBm(1)][SecurityLevel(1)]
        if (packet.OptionalData.Length >= 7)
        {
            subTel = packet.OptionalData[0];
            Buffer.BlockCopy(packet.OptionalData, 1, dest, 0, 4);

            // dBm is stored as a positive attenuation byte (e.g., 65 means -65 dBm); 0xFF means "not measured".
            rssi = packet.OptionalData[5] == 0xFF ? null : -packet.OptionalData[5];
            secLevel = packet.OptionalData[6];
        }

        // Construct the immutable Erp1Telegram object with all extracted values.
        telegram = new Erp1Telegram
        {
            Rorg = rorg,
            Payload = payload,
            SenderId = sender,
            Status = status,
            SubTelNum = subTel,
            DestinationId = dest,
            RssiDbm = rssi,
            SecurityLevel = secLevel
        };
        return true;
    }

    /// <summary>
    /// Converts this <see cref="Erp1Telegram"/> back into a raw <see cref="Esp3Packet"/> ready for UART transmission.
    /// </summary>
    /// <remarks>
    /// Packs the 7-byte ESP3 ERP1 OptionalData header (<c>SubTelNum</c>, <c>DestinationId</c>,
    /// attenuated RSSI byte, and <c>SecurityLevel</c>) and delegates frame assembly to
    /// <see cref="Esp3Codec.CreateRadioErp1Packet"/>.
    /// </remarks>
    /// <returns>An <see cref="Esp3Packet"/> with PacketType <c>0x01</c>.</returns>
    public Esp3Packet ToEsp3Packet()
    {
        // Convert negative dBm back into an unsigned 0..255 byte, or 0xFF if RSSI is not specified.
        byte dBmByte = RssiDbm.HasValue ? (byte)Math.Clamp(-RssiDbm.Value, 0, 255) : (byte)0xFF;

        // Pack the 7-byte ESP3 ERP1 OptionalData header.
        var opt = new byte[7];
        opt[0] = SubTelNum;
        Buffer.BlockCopy(DestinationId, 0, opt, 1, Math.Min(4, DestinationId.Length));
        opt[5] = dBmByte;
        opt[6] = SecurityLevel;

        // Build and return the wrapped ESP3 RadioErp1 packet.
        return Esp3Codec.CreateRadioErp1Packet((byte)Rorg, Payload, SenderId, Status, opt);
    }
}
