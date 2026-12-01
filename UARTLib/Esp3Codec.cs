// ============================================================================
// File: Esp3Codec.cs
// Role in UART / EnOcean Hardware Layer:
//   Think of Esp3Codec as the "shipping department" for EnOcean serial packets:
//   you hand it raw payload bytes or a high-level command, and it wraps them in
//   a standardized ESP3 shipping box (0x55 sync marker, length header, header
//   checksum CRC8H, payload, optional metadata, and data checksum CRC8D) ready
//   to send over a UART serial wire.
//
// C# Keywords Used Here:
//   - "public static class": A utility container that cannot be instantiated
//     with "new"; you call its methods directly on the class name.
//   - "ReadOnlySpan<byte>": A lightweight, zero-copy view over a slice of bytes
//     in memory (array, stack buffer, or slice) without allocating a new array.
//   - "ushort" / "byte": Unsigned 16-bit (0..65535) and 8-bit (0..255) integers.
//   - "ArgumentNullException" / "ArgumentOutOfRangeException": Standard guard
//     exceptions that fail fast if callers pass null or oversized buffers.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Encodes ESP3 packets and commands into raw wire-format byte frames ready to send over UART,
/// and constructs high-level <see cref="Esp3Packet"/> objects for Common Commands and ERP1/ERP2 radio telegrams.
/// </summary>
/// <remarks>
/// Every ESP3 wire frame follows the fixed layout:
/// <c>[0x55 Sync][DataLenHi][DataLenLo][OptLen][PacketType][CRC8H][Data...][OptionalData...][CRC8D]</c>.
/// </remarks>
public static class Esp3Codec
{
    /// <summary>
    /// Serializes an <see cref="Esp3Packet"/> object into a complete ESP3 wire frame (including sync byte and both CRC-8 checksums).
    /// </summary>
    /// <param name="packet">The packet to encode.</param>
    /// <returns>The raw byte array ready to write to the serial port.</returns>
    public static byte[] BuildFrame(Esp3Packet packet)
    {
        // Guard against null packet references before accessing its properties.
        ArgumentNullException.ThrowIfNull(packet);

        // Delegate to the byte-level overload using the packet's type, payload, and optional data.
        return BuildFrame(packet.PacketType, packet.Data, packet.OptionalData);
    }

    /// <summary>
    /// Serializes an ESP3 frame from a typed <see cref="Esp3PacketType"/> enum, payload data, and optional metadata.
    /// </summary>
    /// <param name="packetType">The ESP3 packet category.</param>
    /// <param name="data">The main payload bytes.</param>
    /// <param name="optionalData">Optional trailing metadata bytes (defaults to empty).</param>
    /// <returns>The complete ESP3 byte frame.</returns>
    public static byte[] BuildFrame(
        Esp3PacketType packetType,
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> optionalData = default)
        => BuildFrame((byte)packetType, data, optionalData);

    /// <summary>
    /// Serializes an ESP3 wire frame:
    /// <c>[0x55 Sync][DataLenHi][DataLenLo][OptLen][PacketType][CRC8H][Data...][OptionalData...][CRC8D]</c>.
    /// </summary>
    /// <param name="packetType">Raw 1-byte ESP3 packet type code.</param>
    /// <param name="data">Main payload bytes (<c>ReadOnlySpan&lt;byte&gt;</c>, up to 65,535 bytes).</param>
    /// <param name="optionalData">Optional metadata bytes (up to 255 bytes).</param>
    /// <returns>The complete framed byte array.</returns>
    public static byte[] BuildFrame(
        byte packetType,
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> optionalData = default)
    {
        // ESP3 forbids empty frames and limits Data to 16-bit length (65535) and OptionalData to 8-bit length (255).
        if (data.Length == 0 && optionalData.Length == 0)
            throw new ArgumentException("ESP3 frame must contain at least one data or optional data byte.");
        if (data.Length > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(data), "ESP3 data length cannot exceed 65535 bytes.");
        if (optionalData.Length > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(optionalData), "ESP3 optional data length cannot exceed 255 bytes.");

        // Cast validated lengths into the exact 16-bit and 8-bit wire types.
        ushort dataLen = (ushort)data.Length;
        byte optLen = (byte)optionalData.Length;

        // Allocate: 6-byte header (Sync + 4 header bytes + CRC8H) + Data + OptionalData + 1-byte CRC8D.
        var frame = new byte[6 + dataLen + optLen + 1];
        frame[0] = EnOceanConstants.SyncByte;

        // Split 16-bit dataLen into big-endian high byte (>> 8) and low byte (& 0xFF).
        frame[1] = (byte)(dataLen >> 8);
        frame[2] = (byte)(dataLen & 0xFF);
        frame[3] = optLen;
        frame[4] = packetType;

        // Calculate CRC8H over the 4 header bytes at indices 1..4 using AsSpan(1, 4).
        frame[5] = Crc8Calculator.CalculateCrc(frame.AsSpan(1, 4));

        // Copy main Data and OptionalData immediately after CRC8H.
        if (dataLen > 0)
            data.CopyTo(frame.AsSpan(6, dataLen));
        if (optLen > 0)
            optionalData.CopyTo(frame.AsSpan(6 + dataLen, optLen));

        // Calculate CRC8D over the combined Data + OptionalData region and store it in the final byte.
        frame[6 + dataLen + optLen] = Crc8Calculator.CalculateCrc(frame.AsSpan(6, dataLen + optLen));
        return frame;
    }

    /// <summary>
    /// Builds a complete framed byte array for an ESP3 Common Command (PacketType <c>0x05</c>).
    /// </summary>
    /// <param name="command">The Common Command code.</param>
    /// <param name="parameters">Optional command parameter bytes.</param>
    /// <param name="optionalData">Optional ESP3 metadata bytes.</param>
    /// <returns>The framed raw bytes ready for serial transmission.</returns>
    public static byte[] BuildCommonCommand(
        EnOceanCommonCommand command,
        ReadOnlySpan<byte> parameters = default,
        ReadOnlySpan<byte> optionalData = default)
    {
        // Prepend the 1-byte command code before any parameter bytes.
        var data = new byte[1 + parameters.Length];
        data[0] = (byte)command;
        if (!parameters.IsEmpty)
            parameters.CopyTo(data.AsSpan(1));

        // Wrap the command payload inside a standard ESP3 CommonCommand wire frame.
        return BuildFrame(Esp3PacketType.CommonCommand, data, optionalData);
    }

    /// <summary>
    /// Creates an <see cref="Esp3Packet"/> object representing an ESP3 Common Command (PacketType <c>0x05</c>).
    /// </summary>
    /// <param name="command">The Common Command code.</param>
    /// <param name="parameters">Optional parameter bytes.</param>
    /// <param name="optionalData">Optional ESP3 metadata bytes.</param>
    /// <returns>An <see cref="Esp3Packet"/> instance.</returns>
    public static Esp3Packet CreateCommonCommandPacket(
        EnOceanCommonCommand command,
        byte[]? parameters = null,
        byte[]? optionalData = null)
    {
        // Allocate space for the 1-byte command opcode plus any trailing parameters.
        var paramLen = parameters?.Length ?? 0;
        var data = new byte[1 + paramLen];
        data[0] = (byte)command;
        if (parameters is not null && paramLen > 0)
            Array.Copy(parameters, 0, data, 1, paramLen);

        // Return an Esp3Packet object (not yet serialized to wire bytes).
        return new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.CommonCommand,
            Data = data,
            OptionalData = optionalData ?? Array.Empty<byte>()
        };
    }

    /// <summary>
    /// Builds an ESP3 Radio ERP1 (PacketType 0x01) transmit packet.
    /// Layout: [RORG][Payload...][SenderId(4)][Status(1)] + OptionalData (defaults to 7-byte broadcast optional data if omitted).
    /// </summary>
    /// <param name="rorg">The RORG telegram type byte (e.g., <c>0xF6</c> for RPS or <c>0xD2</c> for VLD).</param>
    /// <param name="payload">The sensor/actuator payload bytes.</param>
    /// <param name="senderId">Exactly 4 bytes representing the sender's EnOcean radio ID.</param>
    /// <param name="status">ERP1 status byte (defaults to <c>0x00</c>).</param>
    /// <param name="optionalData">Optional 7-byte ESP3 ERP1 optional metadata; uses broadcast defaults when <c>null</c>.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/> ready to encode and send.</returns>
    public static Esp3Packet CreateRadioErp1Packet(
        byte rorg,
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> senderId,
        byte status = 0x00,
        byte[]? optionalData = null)
    {
        // EnOcean 32-bit radio IDs must always be exactly 4 bytes long.
        if (senderId.Length != 4)
            throw new ArgumentException("EnOcean sender ID must be exactly 4 bytes.", nameof(senderId));

        // Assemble Data: [RORG(1)][Payload...][SenderId(4)][Status(1)].
        var data = new byte[1 + payload.Length + 4 + 1];
        data[0] = rorg;
        payload.CopyTo(data.AsSpan(1));
        senderId.CopyTo(data.AsSpan(1 + payload.Length));
        data[^1] = status;

        // Default ERP1 TX optional data: SubTelNum=3, DestId=FFFFFFFF (broadcast), dBm=0xFF, SecurityLevel=0.
        var opt = optionalData ?? new byte[] { 0x03, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00 };

        // Construct and return the ERP1 packet model.
        return new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.RadioErp1,
            Data = data,
            OptionalData = opt
        };
    }

    /// <summary>
    /// Builds an ESP3 Radio ERP2 (PacketType 0x0A) transmit packet (used by USB 400J, USB 500U, USB 515, TCM 515).
    /// </summary>
    /// <param name="erp2Payload">Serialized ERP2 frame bytes (header + addresses + payload).</param>
    /// <param name="optionalData">Optional ESP3 ERP2 metadata; defaults to <c>[0x03, 0xFF]</c>.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet CreateRadioErp2Packet(
        ReadOnlySpan<byte> erp2Payload,
        byte[]? optionalData = null)
    {
        // Reject empty ERP2 payloads because ESP3 frames cannot carry zero bytes.
        if (erp2Payload.IsEmpty)
            throw new ArgumentException("ERP2 payload cannot be empty.", nameof(erp2Payload));

        // Default ERP2 TX optional data: SubTelNum=3, dBm=0xFF.
        var opt = optionalData ?? new byte[] { 0x03, 0xFF };

        // Construct and return the ERP2 packet model.
        return new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.RadioErp2,
            Data = erp2Payload.ToArray(),
            OptionalData = opt
        };
    }
}
