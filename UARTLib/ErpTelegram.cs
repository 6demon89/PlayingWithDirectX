// ============================================================================
// File: ErpTelegram.cs
// Role in UART / EnOcean Hardware Layer:
//   Parses and builds EnOcean Radio Protocol telegrams—both ERP1 (classic
//   868/902/315 MHz format, ESP3 PacketType 0x01) and ERP2 (compact modern
//   format used by 902/928 MHz and TCM 515 dongles, ESP3 PacketType 0x0A).
//   Extracts the RORG (telegram family), sensor payload bytes, sender/originator
//   address, destination address, and signal strength (RSSI in dBm).
// ============================================================================

namespace UARTLib;

/// <summary>
/// EnOcean Radio Organization (RORG) identifiers for ERP1 (and mapped ERP2) telegrams.
/// </summary>
/// <remarks>
/// The RORG byte tells the receiver what kind of wireless message arrived (for example,
/// a simple rocker switch press, a 4-byte sensor reading, or a variable-length smart-plug command).
/// </remarks>
public enum EnOceanRorg : byte
{
    /// <summary>Unrecognized or unmapped RORG value.</summary>
    Unknown = 0x00,
    /// <summary>Encrypted Secure Telegram (SEC).</summary>
    Sec = 0x30,
    /// <summary>Secure Telegram with Encapsulation (SEC_ENCAPS).</summary>
    SecEncaps = 0x31,
    /// <summary>Secure Teach-In pairing telegram (SEC_TEACH_IN).</summary>
    SecTeachIn = 0x35,
    /// <summary>4-Byte Sensor telegram (4BS) used by temperature, humidity, CO2, and light sensors.</summary>
    FourBs = 0xA5,
    /// <summary>Addressed Data Telegram (ADT).</summary>
    Adt = 0xA6,
    /// <summary>Smart Ack Reclaim telegram.</summary>
    SmRec = 0xA7,
    /// <summary>Manufacturer-specific System Exchange (SYS_EX).</summary>
    SysEx = 0xC5,
    /// <summary>Smart Ack Learn Request.</summary>
    SmLrReq = 0xC6,
    /// <summary>Smart Ack Learn Answer.</summary>
    SmLrAns = 0xC7,
    /// <summary>Smart Ack Signal telegram.</summary>
    Signal = 0xD0,
    /// <summary>Manufacturer Specific Communication (MSC).</summary>
    Msc = 0xD1,
    /// <summary>Variable Length Data (VLD) telegram used by multi-sensors and actuators.</summary>
    Vld = 0xD2,
    /// <summary>Universal Teach-In (UTE) bidirectional pairing telegram.</summary>
    Ute = 0xD4,
    /// <summary>1-Byte Sensor telegram (1BS) used by simple door/window contact sensors.</summary>
    OneBs = 0xD5,
    /// <summary>Repeated Switch Communication (RPS) used by batteryless wall switches and window handles.</summary>
    Rps = 0xF6
}

/// <summary>
/// ERP2 Address Control field (Header bits 7..5).
/// </summary>
/// <remarks>
/// Indicates the byte length of the Originator (sender) ID and whether a Destination ID is included.
/// </remarks>
public enum Erp2AddressControl : byte
{
    /// <summary>3-byte (24-bit) Originator ID, no Destination ID.</summary>
    Originator24Bit = 0x00,
    /// <summary>4-byte (32-bit) Originator ID, no Destination ID (broadcast).</summary>
    Originator32Bit = 0x01,
    /// <summary>4-byte (32-bit) Originator ID plus 4-byte (32-bit) Destination ID.</summary>
    Originator32BitDestination32Bit = 0x02,
    /// <summary>6-byte (48-bit) Originator ID, no Destination ID.</summary>
    Originator48Bit = 0x03
}

/// <summary>
/// ERP2 Telegram Type field (Header bits 3..0).
/// </summary>
public enum Erp2TelegramType : byte
{
    /// <summary>Repeated Switch Communication (maps to ERP1 RORG 0xF6).</summary>
    Rps = 0x00,
    /// <summary>1-Byte Sensor telegram (maps to ERP1 RORG 0xD5).</summary>
    OneBs = 0x01,
    /// <summary>4-Byte Sensor telegram (maps to ERP1 RORG 0xA5).</summary>
    FourBs = 0x02,
    /// <summary>Smart Ack Signal telegram (maps to ERP1 RORG 0xD0).</summary>
    SmartAckSignal = 0x03,
    /// <summary>Variable Length Data telegram (maps to ERP1 RORG 0xD2).</summary>
    Vld = 0x04,
    /// <summary>Universal Teach-In telegram (maps to ERP1 RORG 0xD4).</summary>
    Ute = 0x05,
    /// <summary>Generic ERP2 Teach-In telegram.</summary>
    TeachIn = 0x06,
    /// <summary>Secure telegram (maps to ERP1 RORG 0x30).</summary>
    Sec = 0x07,
    /// <summary>Secure Teach-In telegram (maps to ERP1 RORG 0x35).</summary>
    SecTeachIn = 0x08,
    /// <summary>Secure Encapsulated telegram (maps to ERP1 RORG 0x31).</summary>
    SecEncaps = 0x09,
    /// <summary>Extended telegram type (next byte specifies the extended type code).</summary>
    Extended = 0x0F
}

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
    /// <param name="packet">The raw ESP3 packet received from the dongle.</param>
    /// <param name="telegram">Receives the parsed <see cref="Erp1Telegram"/> on success, or <c>null</c> on failure.</param>
    /// <returns><c>true</c> if <paramref name="packet"/> is a valid ERP1 packet; otherwise <c>false</c>.</returns>
    public static bool TryParse(Esp3Packet packet, out Erp1Telegram? telegram)
    {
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

        return Esp3Codec.CreateRadioErp1Packet((byte)Rorg, Payload, SenderId, Status, opt);
    }
}

/// <summary>
/// Parsed or constructed EnOcean ERP2 radio telegram (ESP3 PacketType = 0x0A).
/// </summary>
/// <remarks>
/// ERP2 uses a compact bit-packed header instead of a full RORG byte to save airtime on 902/928 MHz and newer 868 MHz modules.
/// </remarks>
public sealed class Erp2Telegram
{
    /// <summary>Gets the 3-bit Address Control field indicating Originator/Destination ID sizes.</summary>
    public Erp2AddressControl AddressControl { get; init; }

    /// <summary>Gets a value indicating whether an optional Extended Header byte follows the main header byte.</summary>
    public bool HasExtendedHeader { get; init; }

    /// <summary>Gets the 4-bit ERP2 Telegram Type code.</summary>
    public Erp2TelegramType TelegramType { get; init; }

    /// <summary>Gets the Extended Header byte when <see cref="HasExtendedHeader"/> is <c>true</c>; otherwise <c>null</c>.</summary>
    public byte? ExtendedHeader { get; init; }

    /// <summary>Gets the Extended Telegram Type byte when <see cref="TelegramType"/> is <see cref="Erp2TelegramType.Extended"/>.</summary>
    public byte? ExtendedTelegramType { get; init; }

    /// <summary>Gets the Originator (sender) address bytes (3, 4, or 6 bytes depending on <see cref="AddressControl"/>).</summary>
    public byte[] OriginatorId { get; init; } = Array.Empty<byte>();

    /// <summary>Gets the 4-byte Destination address when present, or an empty array for broadcast telegrams.</summary>
    public byte[] DestinationId { get; init; } = Array.Empty<byte>();

    /// <summary>Gets the sensor/actuator payload bytes.</summary>
    public byte[] Payload { get; init; } = Array.Empty<byte>();

    /// <summary>Gets optional trailing ERP2 sub-header data bytes (0..3 bytes) when indicated by <see cref="ExtendedHeader"/>.</summary>
    public byte[] OptionalErp2Data { get; init; } = Array.Empty<byte>();

    /// <summary>Gets the sub-telegram count from ESP3 OptionalData.</summary>
    public byte SubTelNum { get; init; } = 3;

    /// <summary>Gets the Received Signal Strength Indicator in dBm (negative value; <c>null</c> if unavailable).</summary>
    public int? RssiDbm { get; init; }

    /// <summary>Gets <see cref="OriginatorId"/> formatted as an uppercase hex string.</summary>
    public string OriginatorHex => Convert.ToHexString(OriginatorId);

    /// <summary>Gets <see cref="DestinationId"/> formatted as hex, or <c>"FFFFFFFF"</c> when no explicit destination was sent.</summary>
    public string DestinationHex => DestinationId.Length > 0 ? Convert.ToHexString(DestinationId) : "FFFFFFFF";

    /// <summary>
    /// Maps the compact 4-bit <see cref="TelegramType"/> to its equivalent ERP1 <see cref="EnOceanRorg"/>
    /// so shared EEP decoders can process ERP1 and ERP2 uniformly.
    /// </summary>
    public EnOceanRorg MappedRorg => TelegramType switch
    {
        Erp2TelegramType.Rps => EnOceanRorg.Rps,
        Erp2TelegramType.OneBs => EnOceanRorg.OneBs,
        Erp2TelegramType.FourBs => EnOceanRorg.FourBs,
        Erp2TelegramType.Vld => EnOceanRorg.Vld,
        Erp2TelegramType.Ute => EnOceanRorg.Ute,
        Erp2TelegramType.Sec => EnOceanRorg.Sec,
        Erp2TelegramType.SecTeachIn => EnOceanRorg.SecTeachIn,
        Erp2TelegramType.SecEncaps => EnOceanRorg.SecEncaps,
        Erp2TelegramType.SmartAckSignal => EnOceanRorg.Signal,
        _ => EnOceanRorg.Unknown
    };

    /// <summary>
    /// Attempts to parse an <see cref="Esp3Packet"/> as an ERP2 radio telegram (PacketType <c>0x0A</c>).
    /// </summary>
    /// <param name="packet">The raw ESP3 packet received from the dongle.</param>
    /// <param name="telegram">Receives the parsed <see cref="Erp2Telegram"/> on success, or <c>null</c> on failure.</param>
    /// <returns><c>true</c> if <paramref name="packet"/> is a valid ERP2 packet; otherwise <c>false</c>.</returns>
    public static bool TryParse(Esp3Packet packet, out Erp2Telegram? telegram)
    {
        telegram = null;

        // Require an ERP2 packet with at least 4 bytes (1 header + minimum 3-byte originator ID).
        if (packet is null || packet.PacketType != (byte)Esp3PacketType.RadioErp2 || packet.Data.Length < 4)
            return false;

        var data = packet.Data;
        int idx = 0;

        // Unpack the 1-byte ERP2 header:
        //   Bits 7..5: Address Control (shift right 5, mask 3 bits with 0x07)
        //   Bit 4:     Extended Header present flag (mask 0x10)
        //   Bits 3..0: Telegram Type (mask 4 bits with 0x0F)
        byte header = data[idx++];
        var addrCtrl = (Erp2AddressControl)((header >> 5) & 0x07);
        bool extHeaderAvailable = (header & 0x10) != 0;
        var telType = (Erp2TelegramType)(header & 0x0F);

        // If bit 4 was set, read the Extended Header byte and extract OptionalErp2Data length (bits 3..2).
        byte? extHeader = null;
        int optErp2Len = 0;
        if (extHeaderAvailable)
        {
            if (idx >= data.Length) return false;
            extHeader = data[idx++];
            optErp2Len = (extHeader.Value >> 2) & 0x03;
        }

        // Determine address and extended-type byte lengths from the header fields.
        int origLen = addrCtrl switch
        {
            Erp2AddressControl.Originator24Bit => 3,
            Erp2AddressControl.Originator32Bit => 4,
            Erp2AddressControl.Originator32BitDestination32Bit => 4,
            Erp2AddressControl.Originator48Bit => 6,
            _ => 0
        };
        int destLen = addrCtrl == Erp2AddressControl.Originator32BitDestination32Bit ? 4 : 0;
        int extTelTypeLen = telType == Erp2TelegramType.Extended ? 1 : 0;

        // Guard against malformed or truncated packets whose declared fields exceed data.Length.
        if (origLen == 0 || idx + origLen + destLen + extTelTypeLen + optErp2Len > data.Length)
            return false;

        // Copy Originator ID bytes.
        var originator = new byte[origLen];
        Buffer.BlockCopy(data, idx, originator, 0, origLen);
        idx += origLen;

        // Copy Destination ID bytes if this address mode includes one.
        var destination = destLen > 0 ? new byte[destLen] : Array.Empty<byte>();
        if (destLen > 0)
        {
            Buffer.BlockCopy(data, idx, destination, 0, destLen);
            idx += destLen;
        }

        // Read the Extended Telegram Type byte when TelegramType == 0x0F.
        byte? extTelType = null;
        if (telType == Erp2TelegramType.Extended)
            extTelType = data[idx++];

        // Remaining bytes contain [Payload...][OptionalErp2Data(optErp2Len)] (CRC is stripped by ESP3 ERP2 encapsulation or optional trailing byte)
        int payloadLen = Math.Max(0, data.Length - idx - optErp2Len);
        var payload = new byte[payloadLen];
        if (payloadLen > 0)
            Buffer.BlockCopy(data, idx, payload, 0, payloadLen);
        idx += payloadLen;

        // Copy any trailing ERP2 optional bytes indicated by the extended header.
        var optErp2 = optErp2Len > 0 ? new byte[optErp2Len] : Array.Empty<byte>();
        if (optErp2Len > 0 && idx + optErp2Len <= data.Length)
            Buffer.BlockCopy(data, idx, optErp2, 0, optErp2Len);

        // Extract ESP3-level OptionalData: byte 0 = SubTelNum, byte 1 = signal attenuation (dBm).
        byte subTel = packet.OptionalData.Length >= 1 ? packet.OptionalData[0] : (byte)0;
        int? rssi = packet.OptionalData.Length >= 2 && packet.OptionalData[1] != 0xFF
            ? -packet.OptionalData[1]
            : null;

        telegram = new Erp2Telegram
        {
            AddressControl = addrCtrl,
            HasExtendedHeader = extHeaderAvailable,
            TelegramType = telType,
            ExtendedHeader = extHeader,
            ExtendedTelegramType = extTelType,
            OriginatorId = originator,
            DestinationId = destination,
            Payload = payload,
            OptionalErp2Data = optErp2,
            SubTelNum = subTel,
            RssiDbm = rssi
        };
        return true;
    }

    /// <summary>
    /// Builds a valid ERP2 raw payload &amp; wraps it in an ESP3 RadioErp2 (0x0A) packet.
    /// </summary>
    /// <param name="telegramType">The 4-bit ERP2 telegram type.</param>
    /// <param name="originatorId">3-, 4-, or 6-byte Originator ID.</param>
    /// <param name="payload">Payload bytes to transmit.</param>
    /// <param name="destinationId">Optional 4-byte Destination ID (only valid with a 4-byte Originator ID).</param>
    /// <param name="extendedHeader">Optional Extended Header byte; when provided, sets bit 4 of the main header.</param>
    /// <param name="extendedTelegramType">Optional Extended Telegram Type byte (used when <paramref name="telegramType"/> is <see cref="Erp2TelegramType.Extended"/>).</param>
    /// <param name="esp3OptionalData">Optional ESP3 OptionalData override (defaults to <c>[0x03, 0xFF]</c>).</param>
    /// <returns>An <see cref="Esp3Packet"/> ready to encode and transmit over UART.</returns>
    public static Esp3Packet BuildEsp3Packet(
        Erp2TelegramType telegramType,
        ReadOnlySpan<byte> originatorId,
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> destinationId = default,
        byte? extendedHeader = null,
        byte? extendedTelegramType = null,
        byte[]? esp3OptionalData = null)
    {
        // Match the (Originator length, Destination length) tuple to the corresponding ERP2 Address Control code.
        Erp2AddressControl addrCtrl = (originatorId.Length, destinationId.Length) switch
        {
            (3, 0) => Erp2AddressControl.Originator24Bit,
            (4, 0) => Erp2AddressControl.Originator32Bit,
            (4, 4) => Erp2AddressControl.Originator32BitDestination32Bit,
            (6, 0) => Erp2AddressControl.Originator48Bit,
            _ => throw new ArgumentException("ERP2 requires 3/4/6-byte OriginatorId (and optional 4-byte DestinationId with 4-byte OriginatorId).")
        };

        var bytes = new List<byte>(16 + payload.Length);

        // Pack AddressControl (bits 7..5), ExtendedHeader flag (bit 4), and TelegramType (bits 3..0) into 1 byte.
        byte header = (byte)(((byte)addrCtrl << 5) | (extendedHeader.HasValue ? 0x10 : 0x00) | ((byte)telegramType & 0x0F));
        bytes.Add(header);

        // Append optional Extended Header, Originator ID, optional Destination ID, optional Extended Type, and Payload.
        if (extendedHeader.HasValue)
            bytes.Add(extendedHeader.Value);

        bytes.AddRange(originatorId.ToArray());
        if (!destinationId.IsEmpty)
            bytes.AddRange(destinationId.ToArray());
        if (telegramType == Erp2TelegramType.Extended)
            bytes.Add(extendedTelegramType ?? 0x00);
        bytes.AddRange(payload.ToArray());

        // Wrap the serialized ERP2 bytes in an ESP3 PacketType 0x0A container.
        return Esp3Codec.CreateRadioErp2Packet(bytes.ToArray(), esp3OptionalData);
    }
}

