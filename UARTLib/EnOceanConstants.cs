// ============================================================================
// File: EnOceanConstants.cs
// Role in UART / EnOcean Hardware Layer:
//   Centralizes the fixed byte codes, serial-port defaults, lookup tables, and
//   hardware identification helpers defined by the EnOcean Serial Protocol 3
//   (ESP3) specification. Other classes use these enums and constants to build
//   commands, interpret responses, and classify connected EnOcean USB dongles.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Utility helpers for combining 4 raw bytes into a 32-bit unsigned integer (<c>uint</c>).
/// </summary>
public static class ConverterHelper
{
    /// <summary>
    /// Converts a 4-byte little-endian array (least-significant byte at index 0) into a 32-bit <c>uint</c>.
    /// </summary>
    /// <param name="bytes">A 4-byte array to convert.</param>
    /// <returns>The combined 32-bit unsigned integer.</returns>
    public static uint ConvertBytesToUint(byte[] bytes)
    {
        // Guard against null or wrong-length arrays before indexing bytes[0..3].
        if (bytes is null)
            throw new ArgumentNullException(nameof(bytes), "Provided arguments are empty.");
        if (bytes.Length != 4)
            throw new ArgumentException("Byte array length must be exactly 4.", nameof(bytes));

        // Shift each byte into its 8-bit lane (0, 8, 16, 24 bits left) and combine them with bitwise OR (|).
        return (uint)((bytes[0]) | (bytes[1] << 8) | (bytes[2] << 16) | (bytes[3] << 24));
    }

    /// <summary>
    /// Converts a 4-byte big-endian span (most-significant byte at index 0, standard in network/EnOcean IDs) into a <c>uint</c>.
    /// </summary>
    /// <param name="bytes">A 4-byte <c>ReadOnlySpan&lt;byte&gt;</c> in big-endian byte order.</param>
    /// <returns>The combined 32-bit unsigned integer.</returns>
    public static uint ConvertBytesToUintBigEndian(ReadOnlySpan<byte> bytes)
    {
        // Ensure exactly 4 bytes (32 bits) were provided.
        if (bytes.Length != 4)
            throw new ArgumentException("Byte span length must be exactly 4.", nameof(bytes));

        // Put bytes[0] in the highest bits (24..31) down to bytes[3] in the lowest bits (0..7).
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }
}

/// <summary>
/// EnOcean Serial Protocol 3 (ESP3) packet types.
/// </summary>
/// <remarks>
/// C# note: <c>: byte</c> means each named enum value is stored as a single 8-bit byte matching the ESP3 wire header.
/// </remarks>
public enum Esp3PacketType : byte
{
    /// <summary>Standard EnOcean Radio Protocol 1 (ERP1) wireless telegram.</summary>
    RadioErp1 = 0x01,
    /// <summary>Reply sent by the USB dongle after executing a command.</summary>
    Response = 0x02,
    /// <summary>Low-level sub-telegram radio diagnostic packet.</summary>
    RadioSubTel = 0x03,
    /// <summary>Unsolicited status notification emitted by the transceiver (e.g., reset ready, TX done).</summary>
    Event = 0x04,
    /// <summary>Command sent from the PC to configure or query the EnOcean dongle.</summary>
    CommonCommand = 0x05,
    /// <summary>Smart Acknowledge (bidirectional battery-powered sensor mailbox) command.</summary>
    SmartAckCommand = 0x06,
    /// <summary>Remote Management (ReMan) configuration packet sent over radio.</summary>
    RemoteManCommand = 0x07,
    /// <summary>Generic EnOcean radio message container.</summary>
    RadioMessage = 0x09,
    /// <summary>Modern EnOcean Radio Protocol 2 (ERP2) compact wireless telegram (used by 902/928 MHz &amp; TCM515).</summary>
    RadioErp2 = 0x0A,
    /// <summary>Configuration command packet.</summary>
    ConfigCommand = 0x0B,
    /// <summary>Acknowledgment confirming a command was accepted for processing.</summary>
    CommandAccepted = 0x0C,
    /// <summary>IEEE 802.15.4 radio packet.</summary>
    Radio802154 = 0x10,
    /// <summary>2.4 GHz command packet.</summary>
    Command24 = 0x11
}

/// <summary>
/// EnOcean ESP3 RESPONSE packet return codes.
/// </summary>
public enum Esp3ReturnCode : byte
{
    /// <summary>Command succeeded.</summary>
    Ok = 0x00,
    /// <summary>Generic error occurred.</summary>
    Error = 0x01,
    /// <summary>Command or feature is not supported by this firmware.</summary>
    NotSupported = 0x02,
    /// <summary>One or more command parameters were invalid.</summary>
    WrongParam = 0x03,
    /// <summary>Operation is not allowed in the current state.</summary>
    OperationDenied = 0x04,
    /// <summary>Memory or configuration lock prevented the operation.</summary>
    LockSet = 0x05,
    /// <summary>Internal buffer was too small for the requested data.</summary>
    BufferTooSmall = 0x06,
    /// <summary>No free internal buffer was available to queue the request.</summary>
    NoFreeBuffer = 0x07
}

/// <summary>
/// EnOcean ESP3 Common Command codes (PacketType = 0x05).
/// </summary>
public enum EnOceanCommonCommand : byte
{
    /// <summary>Put the transceiver into low-power deep sleep.</summary>
    CoWrSleep = 0x01,
    /// <summary>Reboot the transceiver firmware.</summary>
    CoWrReset = 0x02,
    /// <summary>Read firmware version, API version, EURID, chip ID, and app description.</summary>
    CoRdVersion = 0x03,
    /// <summary>Read internal diagnostic system log counters.</summary>
    CoRdSysLog = 0x04,
    /// <summary>Reset internal diagnostic system log counters.</summary>
    CoWrSysLog = 0x05,
    /// <summary>Run the hardware Built-In Self Test (BIST).</summary>
    CoWrBist = 0x06,
    /// <summary>Write a new 4-byte Base ID (limited number of writes allowed in flash).</summary>
    CoWrIdBase = 0x07,
    /// <summary>Read the dongle's 4-byte Base ID and remaining write cycles.</summary>
    CoRdIdBase = 0x08,
    /// <summary>Enable/disable radio repeater mode and repeater hop level.</summary>
    CoWrRepeater = 0x09,
    /// <summary>Read current radio repeater settings.</summary>
    CoRdRepeater = 0x0A,
    /// <summary>Add a hardware radio filter entry (by Device ID, RORG, dBm, or Destination).</summary>
    CoWrFilterAdd = 0x0B,
    /// <summary>Remove a specific hardware radio filter entry.</summary>
    CoWrFilterDel = 0x0C,
    /// <summary>Delete all hardware radio filters.</summary>
    CoWrFilterDelAll = 0x0D,
    /// <summary>Enable or disable the hardware radio filter engine.</summary>
    CoWrFilterEnable = 0x0E,
    /// <summary>Read all currently configured hardware radio filters.</summary>
    CoRdFilter = 0x0F,
    /// <summary>Wait for the end of maturity time before returning radio telegrams.</summary>
    CoWrWaitMaturity = 0x10,
    /// <summary>Enable or disable forwarding of raw sub-telegrams.</summary>
    CoWrSubtel = 0x11,
    /// <summary>Write bytes to transceiver non-volatile memory.</summary>
    CoWrMem = 0x12,
    /// <summary>Read bytes from transceiver non-volatile memory.</summary>
    CoRdMem = 0x13,
    /// <summary>Read start address and length of a transceiver memory area.</summary>
    CoRdMemAddress = 0x14,
    /// <summary>Read legacy security status information.</summary>
    CoRdSecurity = 0x15,
    /// <summary>Write legacy security configuration.</summary>
    CoWrSecurity = 0x16,
    /// <summary>Enable or disable secure learn mode for pairing encrypted sensors.</summary>
    CoWrLearnMode = 0x17,
    /// <summary>Read current secure learn mode state.</summary>
    CoRdLearnMode = 0x18,
    /// <summary>Add an encrypted device entry to the secure device table.</summary>
    CoWrSecureDeviceAdd = 0x19,
    /// <summary>Remove an encrypted device from the secure device table.</summary>
    CoWrSecureDeviceDel = 0x1A,
    /// <summary>Read a secure device entry by its table index.</summary>
    CoRdSecureDeviceByIndex = 0x1B,
    /// <summary>Switch transceiver radio protocol mode (0x00 = ERP1, 0x01 = ERP2).</summary>
    CoWrMode = 0x1C,
    /// <summary>Read the count of paired secure devices.</summary>
    CoRdNumSecureDevices = 0x1D,
    /// <summary>Read a secure device entry by its 4-byte radio ID.</summary>
    CoRdSecureDeviceById = 0x1E,
    /// <summary>Add a Pre-Shared Key (PSK) for a secure device.</summary>
    CoWrSecureDeviceAddPsk = 0x1F,
    /// <summary>Send a secure teach-in telegram.</summary>
    CoWrSecureDeviceSendTeachIn = 0x20,
    /// <summary>Configure a temporary Rolling Code (RLC) acceptance window.</summary>
    CoWrTemporaryRlcWindow = 0x21,
    /// <summary>Read the Pre-Shared Key (PSK) for a secure device.</summary>
    CoRdSecureDevicePsk = 0x22,
    /// <summary>Read remaining radio duty-cycle transmission budget.</summary>
    CoRdDutyCycleLimit = 0x23,
    /// <summary>Change the transceiver UART baud rate.</summary>
    CoSetBaudrate = 0x24,
    /// <summary>Read supported RF frequency band and active protocol (ERP1/ERP2).</summary>
    CoRdFrequencyInfo = 0x25,
    /// <summary>Read hardware step code and silicon revision.</summary>
    CoRdStepCode = 0x27,
    /// <summary>Set Remote Management security code.</summary>
    CoWrReManCode = 0x2E,
    /// <summary>Configure startup delay after power-on/reset.</summary>
    CoWrStartupDelay = 0x2F,
    /// <summary>Enable or disable Remote Management telegram repeating.</summary>
    CoWrReManRepeating = 0x30,
    /// <summary>Read Remote Management telegram repeating state.</summary>
    CoRdReManRepeating = 0x31,
    /// <summary>Set RSSI noise-floor threshold.</summary>
    CoSetNoiseThreshold = 0x32,
    /// <summary>Read current RSSI noise-floor threshold.</summary>
    CoGetNoiseThreshold = 0x33
}

/// <summary>
/// Recognized EnOcean USB transceiver device families.
/// </summary>
public enum EnOceanDeviceFamily
{
    /// <summary>Device family could not be determined.</summary>
    Unknown = 0,
    /// <summary>EnOcean USB 300 (868 MHz, ERP1).</summary>
    Usb300,
    /// <summary>EnOcean USB 300U (902 MHz North America, ERP1).</summary>
    Usb300U,
    /// <summary>EnOcean USB 300C (315 MHz, ERP1).</summary>
    Usb300C,
    /// <summary>EnOcean USB 300DB (dual-band / FT-X hardware).</summary>
    Usb300Db,
    /// <summary>EnOcean USB 310 (external antenna 868 MHz).</summary>
    Usb310,
    /// <summary>EnOcean USB 400J (928 MHz Japan, ERP2).</summary>
    Usb400J,
    /// <summary>EnOcean USB 500U (902 MHz North America, ERP2).</summary>
    Usb500U,
    /// <summary>EnOcean USB 515 (868 MHz, ERP2/ERP1).</summary>
    Usb515,
    /// <summary>EnOcean TCM 310 transceiver module.</summary>
    Tcm310,
    /// <summary>EnOcean TCM 515 transceiver module.</summary>
    Tcm515,
    /// <summary>EnOcean EOP 350 / EDK developer programmer board.</summary>
    Eop350,
    /// <summary>Generic ESP3-compatible transceiver not matching a specific model name.</summary>
    GenericEsp3
}

/// <summary>
/// Provides ESP3 serial protocol constants, prebuilt probe command frames, lookup decoders,
/// and hardware family classification logic.
/// </summary>
public static class EnOceanConstants
{
    /// <summary>Every ESP3 frame starts with the fixed sync byte <c>0x55</c>.</summary>
    public const byte SyncByte = 0x55;
    /// <summary>Default EnOcean ESP3 UART baud rate (57,600 bits per second).</summary>
    public const uint DefaultBaudRate = 57600;
    /// <summary>FTDI USB latency timer in milliseconds (2 ms keeps serial responses snappy).</summary>
    public const byte DefaultLatencyMs = 2;
    /// <summary>Default UART read timeout in milliseconds.</summary>
    public const uint DefaultReadTimeoutMs = 200;
    /// <summary>Default UART write timeout in milliseconds.</summary>
    public const uint DefaultWriteTimeoutMs = 200;
    /// <summary>USB Vendor ID substring identifying FTDI chips in Windows Plug-and-Play device IDs.</summary>
    public const string FtdiVendorIdToken = "VID_0403";

    /// <summary>
    /// ESP3 CO_RD_VERSION (0x03) command frame supported by all EnOcean ESP3 USB devices.
    /// </summary>
    /// <returns>The 8-byte raw ESP3 frame ready to write to the UART port.</returns>
    public static byte[] InitCommand() => new byte[]
    {
        // Sync=0x55, DataLen=0x0001, OptLen=0x00, Type=0x05 (CommonCmd), CRC8H=0x70, Data=0x03 (CO_RD_VERSION), CRC8D=0x09
        0x55, 0x00, 0x01, 0x00, 0x05, 0x70, 0x03, 0x09
    };

    /// <summary>
    /// ESP3 CO_RD_FREQUENCY_INFO (0x25) command frame supported by modern EnOcean USB devices (TCM515/USB515/USB500U/USB400J/etc.).
    /// </summary>
    /// <returns>The 8-byte raw ESP3 frame querying RF frequency and protocol.</returns>
    public static byte[] GetVersionCommand() => new byte[]
    {
        // Sync=0x55, DataLen=0x0001, OptLen=0x00, Type=0x05 (CommonCmd), CRC8H=0x70, Data=0x25 (CO_RD_FREQUENCY_INFO), CRC8D=0xFB
        0x55, 0x00, 0x01, 0x00, 0x05, 0x70, 0x25, 0xFB
    };

    /// <summary>
    /// ESP3 CO_RD_IDBASE (0x08) command frame.
    /// </summary>
    /// <returns>The raw ESP3 frame bytes requesting the dongle's Base ID.</returns>
    public static byte[] GetIdBaseCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoRdIdBase);

    /// <summary>
    /// ESP3 CO_RD_DUTYCYCLE_LIMIT (0x23) command frame.
    /// </summary>
    /// <returns>The raw ESP3 frame bytes requesting the duty-cycle limit status.</returns>
    public static byte[] GetDutyCycleLimitCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoRdDutyCycleLimit);

    /// <summary>
    /// ESP3 CO_RD_STEP_CODE (0x27) command frame.
    /// </summary>
    /// <returns>The raw ESP3 frame bytes requesting the hardware step code.</returns>
    public static byte[] GetStepCodeCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoRdStepCode);

    /// <summary>
    /// ESP3 CO_WR_RESET (0x02) command frame.
    /// </summary>
    /// <returns>The raw ESP3 frame bytes instructing the transceiver to reset.</returns>
    public static byte[] ResetCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoWrReset);

    /// <summary>
    /// ESP3 CO_WR_MODE (0x1C) command frame (0x00 = ERP1, 0x01 = ERP2).
    /// </summary>
    /// <param name="mode">Mode byte: <c>0x00</c> for ERP1 or <c>0x01</c> for ERP2.</param>
    /// <returns>The raw ESP3 frame bytes configuring the transceiver radio mode.</returns>
    public static byte[] SetModeCommand(byte mode) =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoWrMode, new[] { mode });

    /// <summary>
    /// Maps an EnOcean <c>CO_RD_FREQUENCY_INFO</c> frequency code byte to a human-readable band string.
    /// </summary>
    /// <param name="freq">The raw frequency byte returned by the transceiver.</param>
    /// <returns>The matching frequency label (for example, "868.3 MHz"), or an empty string if unrecognized.</returns>
    public static string LookUpFrequency(byte freq) => freq switch
    {
        0x00 => "315 MHz",
        0x01 => "868.3 MHz",
        0x02 => "902.875 MHz",
        0x03 => "925 MHz",
        0x04 => "928 MHz",
        0x20 => "2.4 GHz",
        _ => string.Empty,
    };

    /// <summary>
    /// Maps an EnOcean <c>CO_RD_FREQUENCY_INFO</c> protocol code byte to a human-readable protocol name.
    /// </summary>
    /// <param name="protocol">The raw protocol byte returned by the transceiver.</param>
    /// <returns>The matching protocol name (such as "ERP1" or "ERP2"), or an empty string if unrecognized.</returns>
    public static string LookUpProtocol(byte protocol) => protocol switch
    {
        0x00 => "ERP1",
        0x01 => "ERP2",
        0x10 => "802.15.4",
        0x20 => "Bluetooth",
        0x30 => "Long Range",
        _ => string.Empty
    };

    /// <summary>
    /// Classifies the EnOcean USB device family using app description, FTDI description, frequency, and protocol.
    /// </summary>
    /// <param name="appDescription">Firmware application description string from <c>CO_RD_VERSION</c>.</param>
    /// <param name="ftdiDescription">USB product description string from the FTDI chip.</param>
    /// <param name="frequency">Detected RF frequency string (such as "868.3 MHz").</param>
    /// <param name="protocol">Detected radio protocol string (such as "ERP1" or "ERP2").</param>
    /// <returns>The best matching <see cref="EnOceanDeviceFamily"/> value.</returns>
    public static EnOceanDeviceFamily IdentifyDeviceFamily(
        string? appDescription,
        string? ftdiDescription,
        string? frequency,
        string? protocol)
    {
        // Combine firmware and USB description strings in uppercase for case-insensitive model matching.
        string combined = $"{appDescription} {ftdiDescription}".ToUpperInvariant();

        // Check explicit model tokens first (most specific matches like "USB 300DB" before "USB 300").
        if (combined.Contains("USB 515") || combined.Contains("USB515"))
            return EnOceanDeviceFamily.Usb515;
        if (combined.Contains("USB 500U") || combined.Contains("USB500U"))
            return EnOceanDeviceFamily.Usb500U;
        if (combined.Contains("USB 400J") || combined.Contains("USB400J"))
            return EnOceanDeviceFamily.Usb400J;
        if (combined.Contains("USB 310") || combined.Contains("USB310"))
            return EnOceanDeviceFamily.Usb310;
        if (combined.Contains("USB 300DB") || combined.Contains("USB300DB"))
            return EnOceanDeviceFamily.Usb300Db;
        if (combined.Contains("USB 300U") || combined.Contains("USB300U"))
            return EnOceanDeviceFamily.Usb300U;
        if (combined.Contains("USB 300C") || combined.Contains("USB300C"))
            return EnOceanDeviceFamily.Usb300C;
        if (combined.Contains("USB 300") || combined.Contains("USB300"))
            return EnOceanDeviceFamily.Usb300;
        if (combined.Contains("EOP 350") || combined.Contains("EOP350") || combined.Contains("EDK"))
            return EnOceanDeviceFamily.Eop350;
        if (combined.Contains("TCM515") || combined.Contains("TCM 515"))
            return EnOceanDeviceFamily.Tcm515;
        if (combined.Contains("TCM310") || combined.Contains("TCM 310"))
            return EnOceanDeviceFamily.Tcm310;

        // If the name strings did not identify the model, infer it from the RF band and protocol.
        if (!string.IsNullOrWhiteSpace(frequency))
        {
            if (frequency.Contains("928") || frequency.Contains("925"))
                return EnOceanDeviceFamily.Usb400J;
            if (frequency.Contains("902"))
                return string.Equals(protocol, "ERP2", StringComparison.OrdinalIgnoreCase)
                    ? EnOceanDeviceFamily.Usb500U
                    : EnOceanDeviceFamily.Usb300U;
            if (frequency.Contains("315"))
                return EnOceanDeviceFamily.Usb300C;
            if (frequency.Contains("868"))
                return string.Equals(protocol, "ERP2", StringComparison.OrdinalIgnoreCase)
                    ? EnOceanDeviceFamily.Usb515
                    : EnOceanDeviceFamily.Usb300;
        }

        // Fall back to GenericEsp3 if the device returned an application description at all.
        if (!string.IsNullOrWhiteSpace(appDescription))
            return EnOceanDeviceFamily.GenericEsp3;

        // Otherwise we could not classify this device.
        return EnOceanDeviceFamily.Unknown;
    }
}

