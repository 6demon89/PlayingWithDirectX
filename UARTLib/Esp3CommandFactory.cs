// ============================================================================
// File: Esp3CommandFactory.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the Esp3CommandFactory static class, providing a complete catalog,
//   packet builder, and human-readable formatter for EnOcean ESP3 Common
//   Commands (0x05), Smart Ack Commands (0x06), Remote Management Commands
//   (0x07), Events (0x04), and Responses (0x02).
//
// Everyday Analogy:
//   If your EnOcean USB dongle speaks a compact binary language over UART,
//   Esp3CommandFactory is both your "phrasebook" (AllCommonCommands) and your
//   "translator": its builder methods pack friendly C# arguments (like
//   Enable=true, Baud=115200) into exact ESP3 packets, and DescribePacket
//   turns raw incoming Response/Event packets back into readable English.
//
// C# Language Notes for Beginners:
//   - "public static class": Contains only static properties and helper methods.
//   - "ReadOnlySpan<byte>": Zero-allocation view of byte arrays/slices passed
//     into command builders.
//   - "ArgumentNullException.ThrowIfNull": Built-in guard that immediately
//     throws a clear error if a caller passes null.
// ============================================================================

using System.Globalization;
using System.Text;

namespace UARTLib;

/// <summary>
/// Complete builder &amp; catalog for EnOcean ESP3 Common Commands (0x05), Smart Ack (0x06),
/// Remote Management (0x07), and human-readable ESP3 response / event decoding.
/// </summary>
/// <remarks>
/// Centralizes construction of <see cref="Esp3Packet"/> instances for transceiver control
/// and provides <see cref="DescribePacket"/> for logging and diagnostic UI panels.
/// </remarks>
public static class Esp3CommandFactory
{
    /// <summary>
    /// Gets a catalog of commonly used ESP3 Common Commands with names, descriptions, and sample hex parameters.
    /// </summary>
    /// <remarks>
    /// Useful for populating command dropdowns, hex-sender tools, and inline command documentation.
    /// </remarks>
    public static IReadOnlyList<Esp3CommandDescriptor> AllCommonCommands { get; } = new Esp3CommandDescriptor[]
    {
        new(EnOceanCommonCommand.CoRdVersion, "CO_RD_VERSION", "Read device SW/API/Chip version, EURID & app description"),
        new(EnOceanCommonCommand.CoRdIdBase, "CO_RD_IDBASE", "Read Base ID and remaining write cycles"),
        new(EnOceanCommonCommand.CoRdFrequencyInfo, "CO_RD_FREQUENCY_INFO", "Read RF frequency band and active protocol (ERP1/ERP2)"),
        new(EnOceanCommonCommand.CoRdDutyCycleLimit, "CO_RD_DUTYCYCLE_LIMIT", "Read duty cycle availability & slot timing"),
        new(EnOceanCommonCommand.CoRdStepCode, "CO_RD_STEP_CODE", "Read hardware step code and revision"),
        new(EnOceanCommonCommand.CoRdRepeater, "CO_RD_REPEATER", "Read repeater enable & level"),
        new(EnOceanCommonCommand.CoWrRepeater, "CO_WR_REPEATER", "Configure repeater (enable: 00/01, level: 00/01/02)", "01 01"),
        new(EnOceanCommonCommand.CoRdFilter, "CO_RD_FILTER", "Read active filter table"),
        new(EnOceanCommonCommand.CoWrFilterAdd, "CO_WR_FILTER_ADD", "Add filter (type[1] + value[4] + kind[1])", "00 01 02 03 04 80"),
        new(EnOceanCommonCommand.CoWrFilterDel, "CO_WR_FILTER_DEL", "Delete filter (type[1] + value[4])", "00 01 02 03 04"),
        new(EnOceanCommonCommand.CoWrFilterDelAll, "CO_WR_FILTER_DEL_ALL", "Delete all filters"),
        new(EnOceanCommonCommand.CoWrFilterEnable, "CO_WR_FILTER_ENABLE", "Enable/disable filters (onOff[1] + operator[1])", "01 00"),
        new(EnOceanCommonCommand.CoWrMode, "CO_WR_MODE", "Set transceiver mode (00=ERP1, 01=ERP2)", "00"),
        new(EnOceanCommonCommand.CoWrIdBase, "CO_WR_IDBASE", "Write 4-byte Base ID (limited writes!)", "FF 80 00 00"),
        new(EnOceanCommonCommand.CoWrReset, "CO_WR_RESET", "Reset EnOcean transceiver"),
        new(EnOceanCommonCommand.CoWrSleep, "CO_WR_SLEEP", "Enter deep sleep (4-byte period x10ms)", "00 00 00 64"),
        new(EnOceanCommonCommand.CoWrBist, "CO_WR_BIST", "Execute Built-In Self Test"),
        new(EnOceanCommonCommand.CoRdSysLog, "CO_RD_SYS_LOG", "Read system log counters"),
        new(EnOceanCommonCommand.CoWrSysLog, "CO_WR_SYS_LOG", "Reset system log counters"),
        new(EnOceanCommonCommand.CoWrWaitMaturity, "CO_WR_WAIT_MATURITY", "Wait for end of maturity time (00/01)", "01"),
        new(EnOceanCommonCommand.CoWrSubtel, "CO_WR_SUBTEL", "Enable/disable subtelegram forwarding (00/01)", "01"),
        new(EnOceanCommonCommand.CoRdLearnMode, "CO_RD_LEARNMODE", "Read security learn mode state"),
        new(EnOceanCommonCommand.CoWrLearnMode, "CO_WR_LEARNMODE", "Set learn mode (enable[1]+timeout[4]+ch[1])", "01 00 00 EA 60 00"),
        new(EnOceanCommonCommand.CoRdNumSecureDevices, "CO_RD_NUMSECUREDEVICES", "Read number of taught-in secure devices"),
        new(EnOceanCommonCommand.CoRdSecurity, "CO_RD_SECURITY", "Read security info (legacy)"),
        new(EnOceanCommonCommand.CoRdMemAddress, "CO_RD_MEM_ADDRESS", "Read memory area address/length (area[1])", "00"),
        new(EnOceanCommonCommand.CoSetBaudrate, "CO_SET_BAUDRATE", "Set UART baudrate (00=57600, 01=115200, 02=230400, 03=460800)", "00"),
        new(EnOceanCommonCommand.CoGetNoiseThreshold, "CO_GET_NOISETHRESHOLD", "Read RSSI noise threshold"),
        new(EnOceanCommonCommand.CoSetNoiseThreshold, "CO_SET_NOISETHRESHOLD", "Set RSSI noise threshold", "2E"),
        new(EnOceanCommonCommand.CoRdReManRepeating, "CO_RD_REMAN_REPEATING", "Read Remote Management repeating state"),
        new(EnOceanCommonCommand.CoWrReManRepeating, "CO_WR_REMAN_REPEATING", "Set Remote Management repeating (00/01)", "01"),
    };

    /// <summary>
    /// Creates a <c>CO_WR_SLEEP</c> packet putting the transceiver into deep sleep for <paramref name="periodIn10Ms"/> x 10 ms.
    /// </summary>
    /// <remarks>
    /// Serializes <paramref name="periodIn10Ms"/> into 4 big-endian parameter bytes and wraps them in a
    /// <see cref="EnOceanCommonCommand.CoWrSleep"/> packet.
    /// </remarks>
    /// <param name="periodIn10Ms">Sleep duration in 10-millisecond ticks (big-endian 32-bit unsigned integer).</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet Sleep(uint periodIn10Ms)
    {
        // Split the 32-bit unsigned integer into 4 bytes in big-endian order (most-significant byte first).
        var p = new byte[]
        {
            (byte)(periodIn10Ms >> 24),
            (byte)(periodIn10Ms >> 16),
            (byte)(periodIn10Ms >> 8),
            (byte)(periodIn10Ms & 0xFF)
        };
        return Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrSleep, p);
    }

    /// <summary>
    /// Creates a <c>CO_WR_RESET</c> packet to reboot the EnOcean transceiver.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoWrReset"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet Reset() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrReset);

    /// <summary>
    /// Creates a <c>CO_RD_VERSION</c> packet to query firmware version, EURID, and app description.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoRdVersion"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet ReadVersion() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdVersion);

    /// <summary>
    /// Creates a <c>CO_RD_SYS_LOG</c> packet to read diagnostic counters.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoRdSysLog"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet ReadSysLog() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdSysLog);

    /// <summary>
    /// Creates a <c>CO_WR_SYS_LOG</c> packet to clear diagnostic counters.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoWrSysLog"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet ResetSysLog() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrSysLog);

    /// <summary>
    /// Creates a <c>CO_WR_BIST</c> packet to run the Built-In Self Test.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoWrBist"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet BuiltInSelfTest() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrBist);

    /// <summary>
    /// Creates a <c>CO_RD_IDBASE</c> packet to query the dongle's Base ID.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoRdIdBase"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet ReadIdBase() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdIdBase);

    /// <summary>
    /// Creates a <c>CO_WR_IDBASE</c> packet to write a new 4-byte Base ID into transceiver flash.
    /// </summary>
    /// <remarks>
    /// Validates that <paramref name="baseId"/> is exactly 4 bytes before building the packet,
    /// because EnOcean flash allows only a small fixed number of Base ID writes.
    /// </remarks>
    /// <param name="baseId">Exactly 4 bytes representing the new Base ID.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet WriteIdBase(ReadOnlySpan<byte> baseId)
    {
        // Guard clause: EnOcean Base IDs are always 32 bits (4 bytes).
        if (baseId.Length != 4)
            throw new ArgumentException("Base ID must be 4 bytes.", nameof(baseId));
        return Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrIdBase, baseId.ToArray());
    }

    /// <summary>
    /// Creates a <c>CO_WR_REPEATER</c> packet to turn radio repeating on/off and set hop level.
    /// </summary>
    /// <remarks>
    /// Encodes the 2-byte parameter payload <c>[enable (0/1), level (0..2)]</c>.
    /// </remarks>
    /// <param name="enable"><c>true</c> to enable repeating; <c>false</c> to disable.</param>
    /// <param name="level">Repeater level (<c>0</c> = off, <c>1</c> = 1-level, <c>2</c> = 2-level).</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet WriteRepeater(bool enable, byte level) =>
        Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrRepeater, new byte[] { enable ? (byte)1 : (byte)0, level });

    /// <summary>
    /// Creates a <c>CO_RD_REPEATER</c> packet to query current repeater settings.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoRdRepeater"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet ReadRepeater() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdRepeater);

    /// <summary>
    /// Creates a <c>CO_WR_FILTER_ADD</c> packet to add a hardware radio filter entry.
    /// </summary>
    /// <remarks>
    /// Packs the 6-byte filter layout <c>[FilterType(1)][Value(4)][FilterKind(1)]</c>.
    /// </remarks>
    /// <param name="filterType">What field to filter on (DeviceId, Rorg, Dbm, or DestinationId).</param>
    /// <param name="value4Bytes">The 4-byte filter comparison value.</param>
    /// <param name="kind">Whether matching packets are blocked or allowed.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet AddFilter(Esp3FilterType filterType, ReadOnlySpan<byte> value4Bytes, Esp3FilterKind kind)
    {
        // Filter values in ESP3 are always 4 bytes wide (smaller values are right-aligned/padded).
        if (value4Bytes.Length != 4)
            throw new ArgumentException("Filter value must be 4 bytes.", nameof(value4Bytes));

        // Layout: [FilterType(1)][Value(4)][FilterKind(1)]
        var p = new byte[6];
        p[0] = (byte)filterType;
        value4Bytes.CopyTo(p.AsSpan(1, 4));
        p[5] = (byte)kind;
        return Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrFilterAdd, p);
    }

    /// <summary>
    /// Creates a <c>CO_WR_FILTER_DEL</c> packet to remove a specific hardware filter entry.
    /// </summary>
    /// <remarks>
    /// Packs the 5-byte filter lookup key <c>[FilterType(1)][Value(4)]</c>.
    /// </remarks>
    /// <param name="filterType">The filter type of the entry to remove.</param>
    /// <param name="value4Bytes">The 4-byte filter value of the entry to remove.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet DeleteFilter(Esp3FilterType filterType, ReadOnlySpan<byte> value4Bytes)
    {
        // Ensure the filter value matches the 4-byte ESP3 field width.
        if (value4Bytes.Length != 4)
            throw new ArgumentException("Filter value must be 4 bytes.", nameof(value4Bytes));

        // Layout: [FilterType(1)][Value(4)]
        var p = new byte[5];
        p[0] = (byte)filterType;
        value4Bytes.CopyTo(p.AsSpan(1, 4));
        return Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrFilterDel, p);
    }

    /// <summary>
    /// Creates a <c>CO_WR_FILTER_DEL_ALL</c> packet to clear all hardware filters.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoWrFilterDelAll"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet DeleteAllFilters() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrFilterDelAll);

    /// <summary>
    /// Creates a <c>CO_WR_FILTER_ENABLE</c> packet to enable/disable filtering and choose OR/AND combination logic.
    /// </summary>
    /// <remarks>
    /// Encodes the 2-byte parameter payload <c>[enable (0/1), operator (0 = OR, 1 = AND)]</c>.
    /// </remarks>
    /// <param name="enable"><c>true</c> to turn filters on; <c>false</c> to turn them off.</param>
    /// <param name="useAndOperator"><c>true</c> for AND logic across filters; <c>false</c> for OR logic.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet EnableFilters(bool enable, bool useAndOperator = false) =>
        Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrFilterEnable, new byte[] { enable ? (byte)1 : (byte)0, useAndOperator ? (byte)1 : (byte)0 });

    /// <summary>
    /// Creates a <c>CO_RD_FILTER</c> packet to read all active hardware filters.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoRdFilter"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet ReadFilters() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdFilter);

    /// <summary>
    /// Creates a <c>CO_WR_WAIT_MATURITY</c> packet controlling whether telegrams wait for maturity time.
    /// </summary>
    /// <remarks>
    /// Passes a single boolean byte (<c>1</c> or <c>0</c>) to <see cref="EnOceanCommonCommand.CoWrWaitMaturity"/>.
    /// </remarks>
    /// <param name="enable"><c>true</c> to wait for maturity time; <c>false</c> to forward immediately.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet SetWaitMaturity(bool enable) =>
        Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrWaitMaturity, new byte[] { enable ? (byte)1 : (byte)0 });

    /// <summary>
    /// Creates a <c>CO_WR_SUBTEL</c> packet enabling or disabling raw sub-telegram forwarding.
    /// </summary>
    /// <remarks>
    /// Passes a single boolean byte (<c>1</c> or <c>0</c>) to <see cref="EnOceanCommonCommand.CoWrSubtel"/>.
    /// </remarks>
    /// <param name="enable"><c>true</c> to forward sub-telegrams; <c>false</c> to suppress them.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet SetSubTelForwarding(bool enable) =>
        Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrSubtel, new byte[] { enable ? (byte)1 : (byte)0 });

    /// <summary>
    /// Creates a <c>CO_WR_MODE</c> packet switching between ERP1 (<c>0x00</c>) and ERP2 (<c>0x01</c>).
    /// </summary>
    /// <remarks>
    /// Passes <c>0x01</c> when <paramref name="erp2"/> is <c>true</c>, or <c>0x00</c> otherwise,
    /// to <see cref="EnOceanCommonCommand.CoWrMode"/>.
    /// </remarks>
    /// <param name="erp2"><c>true</c> for ERP2 mode; <c>false</c> for ERP1 mode.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet SetTransceiverMode(bool erp2) =>
        Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrMode, new byte[] { erp2 ? (byte)0x01 : (byte)0x00 });

    /// <summary>
    /// Creates a <c>CO_RD_DUTYCYCLE_LIMIT</c> packet to query duty-cycle transmit allowance.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoRdDutyCycleLimit"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet ReadDutyCycleLimit() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdDutyCycleLimit);

    /// <summary>
    /// Creates a <c>CO_RD_FREQUENCY_INFO</c> packet to query RF frequency and protocol mode.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoRdFrequencyInfo"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet ReadFrequencyInfo() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdFrequencyInfo);

    /// <summary>
    /// Creates a <c>CO_RD_STEP_CODE</c> packet to query hardware revision step code.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoRdStepCode"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet ReadStepCode() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdStepCode);

    /// <summary>
    /// Creates a <c>CO_SET_BAUDRATE</c> packet (<c>00</c>=57600, <c>01</c>=115200, <c>02</c>=230400, <c>03</c>=460800).
    /// </summary>
    /// <remarks>
    /// Sends <paramref name="baudCode"/> as a 1-byte parameter to <see cref="EnOceanCommonCommand.CoSetBaudrate"/>.
    /// </remarks>
    /// <param name="baudCode">ESP3 baud rate selector byte.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet SetBaudrate(byte baudCode) => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoSetBaudrate, new[] { baudCode });

    /// <summary>
    /// Creates a <c>CO_GET_NOISETHRESHOLD</c> packet to read the RSSI noise threshold.
    /// </summary>
    /// <remarks>
    /// Wraps <see cref="EnOceanCommonCommand.CoGetNoiseThreshold"/> with no additional parameter bytes.
    /// </remarks>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet GetNoiseThreshold() => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoGetNoiseThreshold);

    /// <summary>
    /// Creates a <c>CO_SET_NOISETHRESHOLD</c> packet to set the RSSI noise threshold.
    /// </summary>
    /// <remarks>
    /// Sends <paramref name="level"/> as a 1-byte parameter to <see cref="EnOceanCommonCommand.CoSetNoiseThreshold"/>.
    /// </remarks>
    /// <param name="level">Threshold byte level.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet SetNoiseThreshold(byte level) => Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoSetNoiseThreshold, new[] { level });

    /// <summary>
    /// Builds an ESP3 Smart Ack Command packet (PacketType = 0x06).
    /// </summary>
    /// <remarks>
    /// Allocates a buffer starting with <paramref name="code"/> at index 0 followed by any optional
    /// <paramref name="parameters"/>, wrapped inside an <see cref="Esp3PacketType.SmartAckCommand"/> packet.
    /// </remarks>
    /// <param name="code">The Smart Ack command identifier.</param>
    /// <param name="parameters">Optional parameter bytes appended after the command byte.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet CreateSmartAckCommand(SmartAckCommandCode code, byte[]? parameters = null)
    {
        // Allocate Data for 1 command code byte plus any optional parameter bytes.
        // C# note: "parameters?.Length ?? 0" yields 0 if parameters is null.
        var data = new byte[1 + (parameters?.Length ?? 0)];
        data[0] = (byte)code;

        // C# note: "is { Length: > 0 }" is property pattern matching that safely checks non-null and non-empty.
        if (parameters is { Length: > 0 })
            Buffer.BlockCopy(parameters, 0, data, 1, parameters.Length);

        return new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.SmartAckCommand,
            Data = data
        };
    }

    /// <summary>
    /// Builds an ESP3 Remote Management Command packet (PacketType = 0x07).
    /// </summary>
    /// <remarks>
    /// Packs the big-endian function number, manufacturer ID, and message payload into <c>Data</c>,
    /// and packs the 4-byte destination/source IDs, dBm attenuation, and delay flag into 10-byte <c>OptionalData</c>.
    /// </remarks>
    /// <param name="functionNumber">16-bit Remote Management function number.</param>
    /// <param name="manufacturerId">16-bit EnOcean manufacturer ID.</param>
    /// <param name="messageData">Variable-length Remote Management message payload.</param>
    /// <param name="destinationId">4-byte target device radio ID.</param>
    /// <param name="sourceId">4-byte sender radio ID (usually the dongle's Base ID or EURID).</param>
    /// <param name="dBm">Transmit signal attenuation byte (<c>0xFF</c> = default).</param>
    /// <param name="sendWithDelay"><c>true</c> to transmit after a random delay; <c>false</c> to send immediately.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet CreateRemoteManagementCommand(
        ushort functionNumber,
        ushort manufacturerId,
        ReadOnlySpan<byte> messageData,
        ReadOnlySpan<byte> destinationId,
        ReadOnlySpan<byte> sourceId,
        byte dBm = 0xFF,
        bool sendWithDelay = false)
    {
        // Both addresses must be exactly 4 bytes (32-bit EnOcean IDs).
        if (destinationId.Length != 4)
            throw new ArgumentException("Destination ID must be 4 bytes.", nameof(destinationId));
        if (sourceId.Length != 4)
            throw new ArgumentException("Source ID must be 4 bytes.", nameof(sourceId));

        // Pack Data: [FunctionNumber(2, big-endian)][ManufacturerId(2, big-endian)][MessageData...]
        var data = new byte[4 + messageData.Length];
        data[0] = (byte)(functionNumber >> 8);
        data[1] = (byte)(functionNumber & 0xFF);
        data[2] = (byte)(manufacturerId >> 8);
        data[3] = (byte)(manufacturerId & 0xFF);
        messageData.CopyTo(data.AsSpan(4));

        // Pack 10-byte OptionalData: [DestinationId(4)][SourceId(4)][dBm(1)][SendWithDelay(1)]
        var optional = new byte[10];
        destinationId.CopyTo(optional.AsSpan(0, 4));
        sourceId.CopyTo(optional.AsSpan(4, 4));
        optional[8] = dBm;
        optional[9] = sendWithDelay ? (byte)0x01 : (byte)0x00;

        return new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.RemoteManCommand,
            Data = data,
            OptionalData = optional
        };
    }

    /// <summary>
    /// Formats a human-readable summary of an ESP3 Event (0x04) or Response (0x02) packet.
    /// </summary>
    /// <remarks>
    /// Recognizes common Response payload shapes (<c>CO_RD_VERSION</c>, <c>CO_RD_IDBASE</c>,
    /// <c>CO_RD_FREQUENCY_INFO</c>, <c>CO_RD_DUTYCYCLE_LIMIT</c>) as well as Events, Common Commands,
    /// Smart Ack commands, and Remote Management frames.
    /// </remarks>
    /// <param name="packet">The ESP3 packet to describe.</param>
    /// <returns>A concise single-line summary suitable for logs and UI status views.</returns>
    public static string DescribePacket(Esp3Packet packet)
    {
        // Guard against null packet input.
        ArgumentNullException.ThrowIfNull(packet);

        // Branch on the strongly-typed KnownPacketType enum.
        switch (packet.KnownPacketType)
        {
            case Esp3PacketType.Response:
            {
                if (packet.Data.Length == 0) return "RESPONSE (empty)";
                var rc = (Esp3ReturnCode)packet.Data[0];

                // CO_RD_VERSION response is 33 bytes: [RC(1)][AppVer(4)][ApiVer(4)][EURID(4)][ChipVer(4)][AppDesc(16)]
                if (rc == Esp3ReturnCode.Ok && packet.Data.Length >= 33)
                {
                    var appVer = $"{packet.Data[1]}.{packet.Data[2]}.{packet.Data[3]}.{packet.Data[4]}";
                    var eurId = Convert.ToHexString(packet.Data.AsSpan(9, 4));

                    // Scan up to 16 ASCII bytes, stopping at null (0x00) or unprogrammed flash (0xFF) padding.
                    int descLen = 0;
                    while (descLen < 16 && 17 + descLen < packet.Data.Length && packet.Data[17 + descLen] != 0x00 && packet.Data[17 + descLen] != 0xFF)
                        descLen++;
                    var desc = Encoding.ASCII.GetString(packet.Data, 17, descLen).Trim();
                    return $"RET_OK · Version {appVer} · EURID {eurId} · {desc}";
                }

                // CO_RD_IDBASE response has 5 Data bytes ([RC(1)][BaseId(4)]) and 1 OptionalData byte (writes left).
                if (rc == Esp3ReturnCode.Ok && packet.Data.Length == 5 && packet.OptionalData.Length == 1)
                {
                    var baseId = Convert.ToHexString(packet.Data.AsSpan(1, 4));
                    return $"RET_OK · BaseID {baseId} ({packet.OptionalData[0]} writes left)";
                }

                // CO_RD_FREQUENCY_INFO response has 3 Data bytes: [RC(1)][FrequencyCode(1)][ProtocolCode(1)]
                if (rc == Esp3ReturnCode.Ok && packet.Data.Length == 3)
                {
                    string freq = EnOceanConstants.LookUpFrequency(packet.Data[1]);
                    string proto = EnOceanConstants.LookUpProtocol(packet.Data[2]);
                    if (!string.IsNullOrEmpty(freq) || !string.IsNullOrEmpty(proto))
                        return $"RET_OK · {freq} · {proto}".Trim(' ', '·');
                }

                // CO_RD_DUTYCYCLE_LIMIT response has 7 Data bytes including available %, slots, and 16-bit period.
                if (rc == Esp3ReturnCode.Ok && packet.Data.Length == 7)
                {
                    return $"RET_OK · DutyCycle Available={packet.Data[1]}%, Slots={packet.Data[2]}, Period={((packet.Data[3] << 8) | packet.Data[4])}s";
                }

                // Generic fallback for any other Response code/length.
                return packet.Data.Length > 1
                    ? $"RET_{rc.ToString().ToUpperInvariant()} · Data={Convert.ToHexString(packet.Data.AsSpan(1))}"
                    : $"RET_{rc.ToString().ToUpperInvariant()}";
            }

            case Esp3PacketType.Event:
            {
                if (packet.Data.Length == 0) return "EVENT (empty)";
                var ev = (Esp3EventCode)packet.Data[0];

                // Use Enum.IsDefined so unknown future event codes print as hex instead of raw numbers.
                string evName = Enum.IsDefined(typeof(Esp3EventCode), ev) ? ev.ToString() : $"0x{packet.Data[0]:X2}";
                return packet.Data.Length > 1
                    ? $"EVENT {evName} · {Convert.ToHexString(packet.Data.AsSpan(1))}"
                    : $"EVENT {evName}";
            }

            case Esp3PacketType.CommonCommand:
            {
                if (packet.Data.Length == 0) return "COMMON_CMD (empty)";
                var cmd = (EnOceanCommonCommand)packet.Data[0];
                string cmdName = Enum.IsDefined(typeof(EnOceanCommonCommand), cmd) ? cmd.ToString() : $"0x{packet.Data[0]:X2}";
                return packet.Data.Length > 1
                    ? $"CMD {cmdName} ({Convert.ToHexString(packet.Data.AsSpan(1))})"
                    : $"CMD {cmdName}";
            }

            case Esp3PacketType.SmartAckCommand:
            {
                if (packet.Data.Length == 0) return "SMART_ACK (empty)";
                var sa = (SmartAckCommandCode)packet.Data[0];
                string saName = Enum.IsDefined(typeof(SmartAckCommandCode), sa) ? sa.ToString() : $"0x{packet.Data[0]:X2}";
                return $"SMART_ACK {saName}";
            }

            case Esp3PacketType.RemoteManCommand:
            {
                // Combine the first two 16-bit big-endian fields (Function Number and Manufacturer ID).
                if (packet.Data.Length >= 4)
                {
                    ushort fn = (ushort)((packet.Data[0] << 8) | packet.Data[1]);
                    ushort mfr = (ushort)((packet.Data[2] << 8) | packet.Data[3]);
                    return string.Format(CultureInfo.InvariantCulture, "REMAN Fn=0x{0:X4} Mfr=0x{1:X3}", fn, mfr);
                }
                return "REMAN";
            }

            default:
                // For radio or unrecognized packet types, fall back to Esp3Packet.ToString().
                return packet.ToString();
        }
    }
}
