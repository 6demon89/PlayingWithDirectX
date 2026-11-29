namespace UARTLib;

/// <summary>
/// EnOcean Radio Organization (RORG) identifiers for ERP1 (and mapped ERP2) telegrams.
/// </summary>
public enum EnOceanRorg : byte
{
    Unknown = 0x00,
    Sec = 0x30,
    SecEncaps = 0x31,
    SecTeachIn = 0x35,
    FourBs = 0xA5,
    Adt = 0xA6,
    SmRec = 0xA7,
    SysEx = 0xC5,
    SmLrReq = 0xC6,
    SmLrAns = 0xC7,
    Signal = 0xD0,
    Msc = 0xD1,
    Vld = 0xD2,
    Ute = 0xD4,
    OneBs = 0xD5,
    Rps = 0xF6
}

/// <summary>
/// ERP2 Address Control field (Header bits 7..5).
/// </summary>
public enum Erp2AddressControl : byte
{
    Originator24Bit = 0x00,
    Originator32Bit = 0x01,
    Originator32BitDestination32Bit = 0x02,
    Originator48Bit = 0x03
}

/// <summary>
/// ERP2 Telegram Type field (Header bits 3..0).
/// </summary>
public enum Erp2TelegramType : byte
{
    Rps = 0x00,
    OneBs = 0x01,
    FourBs = 0x02,
    SmartAckSignal = 0x03,
    Vld = 0x04,
    Ute = 0x05,
    TeachIn = 0x06,
    Sec = 0x07,
    SecTeachIn = 0x08,
    SecEncaps = 0x09,
    Extended = 0x0F
}

/// <summary>
/// Parsed or constructed EnOcean ERP1 radio telegram (ESP3 PacketType = 0x01).
/// </summary>
public sealed class Erp1Telegram
{
    public EnOceanRorg Rorg { get; init; }
    public byte[] Payload { get; init; } = Array.Empty<byte>();
    public byte[] SenderId { get; init; } = new byte[4];
    public byte Status { get; init; }
    public byte SubTelNum { get; init; } = 3;
    public byte[] DestinationId { get; init; } = { 0xFF, 0xFF, 0xFF, 0xFF };
    public int? RssiDbm { get; init; }
    public byte SecurityLevel { get; init; }

    public string SenderHex => Convert.ToHexString(SenderId);
    public string DestinationHex => Convert.ToHexString(DestinationId);
    public int RepeaterCount => Status & 0x0F;
    public bool IsT21 => (Status & 0x20) != 0;
    public bool IsNu => (Status & 0x10) != 0;

    public static bool TryParse(Esp3Packet packet, out Erp1Telegram? telegram)
    {
        telegram = null;
        if (packet is null || packet.PacketType != (byte)Esp3PacketType.RadioErp1 || packet.Data.Length < 7)
            return false;

        var data = packet.Data;
        var rorg = (EnOceanRorg)data[0];
        int payloadLen = data.Length - 6; // minus RORG(1), Sender(4), Status(1)
        var payload = new byte[payloadLen];
        if (payloadLen > 0)
            Buffer.BlockCopy(data, 1, payload, 0, payloadLen);

        var sender = new byte[4];
        Buffer.BlockCopy(data, data.Length - 5, sender, 0, 4);
        byte status = data[^1];

        byte subTel = 0;
        var dest = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF };
        int? rssi = null;
        byte secLevel = 0;

        if (packet.OptionalData.Length >= 7)
        {
            subTel = packet.OptionalData[0];
            Buffer.BlockCopy(packet.OptionalData, 1, dest, 0, 4);
            rssi = packet.OptionalData[5] == 0xFF ? null : -packet.OptionalData[5];
            secLevel = packet.OptionalData[6];
        }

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

    public Esp3Packet ToEsp3Packet()
    {
        byte dBmByte = RssiDbm.HasValue ? (byte)Math.Clamp(-RssiDbm.Value, 0, 255) : (byte)0xFF;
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
public sealed class Erp2Telegram
{
    public Erp2AddressControl AddressControl { get; init; }
    public bool HasExtendedHeader { get; init; }
    public Erp2TelegramType TelegramType { get; init; }
    public byte? ExtendedHeader { get; init; }
    public byte? ExtendedTelegramType { get; init; }
    public byte[] OriginatorId { get; init; } = Array.Empty<byte>();
    public byte[] DestinationId { get; init; } = Array.Empty<byte>();
    public byte[] Payload { get; init; } = Array.Empty<byte>();
    public byte[] OptionalErp2Data { get; init; } = Array.Empty<byte>();
    public byte SubTelNum { get; init; } = 3;
    public int? RssiDbm { get; init; }

    public string OriginatorHex => Convert.ToHexString(OriginatorId);
    public string DestinationHex => DestinationId.Length > 0 ? Convert.ToHexString(DestinationId) : "FFFFFFFF";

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

    public static bool TryParse(Esp3Packet packet, out Erp2Telegram? telegram)
    {
        telegram = null;
        if (packet is null || packet.PacketType != (byte)Esp3PacketType.RadioErp2 || packet.Data.Length < 4)
            return false;

        var data = packet.Data;
        int idx = 0;

        byte header = data[idx++];
        var addrCtrl = (Erp2AddressControl)((header >> 5) & 0x07);
        bool extHeaderAvailable = (header & 0x10) != 0;
        var telType = (Erp2TelegramType)(header & 0x0F);

        byte? extHeader = null;
        int optErp2Len = 0;
        if (extHeaderAvailable)
        {
            if (idx >= data.Length) return false;
            extHeader = data[idx++];
            optErp2Len = (extHeader.Value >> 2) & 0x03;
        }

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

        if (origLen == 0 || idx + origLen + destLen + extTelTypeLen + optErp2Len > data.Length)
            return false;

        var originator = new byte[origLen];
        Buffer.BlockCopy(data, idx, originator, 0, origLen);
        idx += origLen;

        var destination = destLen > 0 ? new byte[destLen] : Array.Empty<byte>();
        if (destLen > 0)
        {
            Buffer.BlockCopy(data, idx, destination, 0, destLen);
            idx += destLen;
        }

        byte? extTelType = null;
        if (telType == Erp2TelegramType.Extended)
            extTelType = data[idx++];

        // Remaining bytes contain [Payload...][OptionalErp2Data(optErp2Len)] (CRC is stripped by ESP3 ERP2 encapsulation or optional trailing byte)
        int payloadLen = Math.Max(0, data.Length - idx - optErp2Len);
        var payload = new byte[payloadLen];
        if (payloadLen > 0)
            Buffer.BlockCopy(data, idx, payload, 0, payloadLen);
        idx += payloadLen;

        var optErp2 = optErp2Len > 0 ? new byte[optErp2Len] : Array.Empty<byte>();
        if (optErp2Len > 0 && idx + optErp2Len <= data.Length)
            Buffer.BlockCopy(data, idx, optErp2, 0, optErp2Len);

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
    /// Builds a valid ERP2 raw payload & wraps it in an ESP3 RadioErp2 (0x0A) packet.
    /// </summary>
    public static Esp3Packet BuildEsp3Packet(
        Erp2TelegramType telegramType,
        ReadOnlySpan<byte> originatorId,
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> destinationId = default,
        byte? extendedHeader = null,
        byte? extendedTelegramType = null,
        byte[]? esp3OptionalData = null)
    {
        Erp2AddressControl addrCtrl = (originatorId.Length, destinationId.Length) switch
        {
            (3, 0) => Erp2AddressControl.Originator24Bit,
            (4, 0) => Erp2AddressControl.Originator32Bit,
            (4, 4) => Erp2AddressControl.Originator32BitDestination32Bit,
            (6, 0) => Erp2AddressControl.Originator48Bit,
            _ => throw new ArgumentException("ERP2 requires 3/4/6-byte OriginatorId (and optional 4-byte DestinationId with 4-byte OriginatorId).")
        };

        var bytes = new List<byte>(16 + payload.Length);
        byte header = (byte)(((byte)addrCtrl << 5) | (extendedHeader.HasValue ? 0x10 : 0x00) | ((byte)telegramType & 0x0F));
        bytes.Add(header);

        if (extendedHeader.HasValue)
            bytes.Add(extendedHeader.Value);

        bytes.AddRange(originatorId.ToArray());
        if (!destinationId.IsEmpty)
            bytes.AddRange(destinationId.ToArray());
        if (telegramType == Erp2TelegramType.Extended)
            bytes.Add(extendedTelegramType ?? 0x00);
        bytes.AddRange(payload.ToArray());

        return Esp3Codec.CreateRadioErp2Packet(bytes.ToArray(), esp3OptionalData);
    }
}

