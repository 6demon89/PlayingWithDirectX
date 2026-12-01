// ============================================================================
// File: Erp2Telegram.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the Erp2Telegram class for parsing and building compact EnOcean
//   Radio Protocol 2 (ERP2) telegrams (used by 902/928 MHz and modern 868 MHz
//   TCM 515 / USB 515 dongles inside ESP3 PacketType 0x0A frames).
//
// Everyday Analogy:
//   If ERP1 is a full-size paper shipping box, ERP2 is a sleek express pouch
//   that packs address sizes, flags, and message type into a single 8-bit
//   header byte so wireless devices finish transmitting faster and save even
//   more battery/harvested energy. Erp2Telegram unpacks that express pouch and
//   translates its compact type code into the standard EnOceanRorg enum so
//   the rest of the EEP engine works identically for both ERP1 and ERP2.
//
// C# Language Notes for Beginners:
//   - "public sealed class": Cannot be subclassed.
//   - "{ get; init; }": Properties can only be set during object creation.
//   - "ReadOnlySpan<byte>": Zero-copy view of byte buffers passed into
//     BuildEsp3Packet.
//   - Tuple switch "(originatorId.Length, destinationId.Length) switch":
//     Matches two values at once cleanly without nested if/else chains.
// ============================================================================

namespace UARTLib;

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
    /// <remarks>
    /// Unpacks the 1-byte bit-packed ERP2 header (AddressControl, Extended Header flag, TelegramType),
    /// variable-length Originator/Destination IDs, payload bytes, trailing optional ERP2 bytes,
    /// and ESP3-level SubTelNum/RSSI metadata.
    /// </remarks>
    /// <param name="packet">The raw ESP3 packet received from the dongle.</param>
    /// <param name="telegram">Receives the parsed <see cref="Erp2Telegram"/> on success, or <c>null</c> on failure.</param>
    /// <returns><c>true</c> if <paramref name="packet"/> is a valid ERP2 packet; otherwise <c>false</c>.</returns>
    public static bool TryParse(Esp3Packet packet, out Erp2Telegram? telegram)
    {
        // Initialize out parameter before validation checks.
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

        // Assemble and return the parsed Erp2Telegram.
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
    /// <remarks>
    /// Selects the matching <see cref="Erp2AddressControl"/> mode from the lengths of
    /// <paramref name="originatorId"/> and <paramref name="destinationId"/>, serializes the ERP2 header
    /// and payload bytes, and wraps them via <see cref="Esp3Codec.CreateRadioErp2Packet"/>.
    /// </remarks>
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
