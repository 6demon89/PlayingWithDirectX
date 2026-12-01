// ============================================================================
// File: EnOceanConstants.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the EnOceanConstants static class, centralizing the fixed byte
//   codes, serial-port defaults, prebuilt probe command frames, lookup decoders,
//   and hardware identification helpers from the EnOcean Serial Protocol 3 (ESP3).
//
// Everyday Analogy:
//   Think of EnOceanConstants as the laminated quick-reference card taped next
//   to a radio operator's desk: it lists the standard serial speed (57,600 baud),
//   the magic "start of packet" byte (0x55), ready-to-send "hello, who are you?"
//   frames, and charts that turn raw numbers like 0x01 into "868.3 MHz".
//
// C# Language Notes for Beginners:
//   - "public static class": Holds only constants and static helper methods;
//     cannot be instantiated with "new".
//   - "const": A compile-time constant value that never changes.
//   - "switch" expression: Maps a raw byte code to its readable string label.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Provides ESP3 serial protocol constants, prebuilt probe command frames, lookup decoders,
/// and hardware family classification logic.
/// </summary>
/// <remarks>
/// Used during UART port initialization, device probing, and packet formatting across
/// all EnOcean USB transceiver families.
/// </remarks>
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
    /// <remarks>
    /// Returns a pre-computed 8-byte frame (including both CRC8 checksums) so callers can probe
    /// any connected UART port without running the frame builder first.
    /// </remarks>
    /// <returns>The 8-byte raw ESP3 frame ready to write to the UART port.</returns>
    public static byte[] InitCommand() => new byte[]
    {
        // Sync=0x55, DataLen=0x0001, OptLen=0x00, Type=0x05 (CommonCmd), CRC8H=0x70, Data=0x03 (CO_RD_VERSION), CRC8D=0x09
        0x55, 0x00, 0x01, 0x00, 0x05, 0x70, 0x03, 0x09
    };

    /// <summary>
    /// ESP3 CO_RD_FREQUENCY_INFO (0x25) command frame supported by modern EnOcean USB devices (TCM515/USB515/USB500U/USB400J/etc.).
    /// </summary>
    /// <remarks>
    /// Returns a pre-computed 8-byte frame querying the transceiver's RF band and active radio protocol.
    /// </remarks>
    /// <returns>The 8-byte raw ESP3 frame querying RF frequency and protocol.</returns>
    public static byte[] GetVersionCommand() => new byte[]
    {
        // Sync=0x55, DataLen=0x0001, OptLen=0x00, Type=0x05 (CommonCmd), CRC8H=0x70, Data=0x25 (CO_RD_FREQUENCY_INFO), CRC8D=0xFB
        0x55, 0x00, 0x01, 0x00, 0x05, 0x70, 0x25, 0xFB
    };

    /// <summary>
    /// ESP3 CO_RD_IDBASE (0x08) command frame.
    /// </summary>
    /// <remarks>
    /// Delegates to <see cref="Esp3Codec.BuildCommonCommand"/> to encode the 1-byte command frame.
    /// </remarks>
    /// <returns>The raw ESP3 frame bytes requesting the dongle's Base ID.</returns>
    public static byte[] GetIdBaseCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoRdIdBase);

    /// <summary>
    /// ESP3 CO_RD_DUTYCYCLE_LIMIT (0x23) command frame.
    /// </summary>
    /// <remarks>
    /// Delegates to <see cref="Esp3Codec.BuildCommonCommand"/> to query remaining transmit duty-cycle budget.
    /// </remarks>
    /// <returns>The raw ESP3 frame bytes requesting the duty-cycle limit status.</returns>
    public static byte[] GetDutyCycleLimitCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoRdDutyCycleLimit);

    /// <summary>
    /// ESP3 CO_RD_STEP_CODE (0x27) command frame.
    /// </summary>
    /// <remarks>
    /// Delegates to <see cref="Esp3Codec.BuildCommonCommand"/> to query silicon step code and hardware revision.
    /// </remarks>
    /// <returns>The raw ESP3 frame bytes requesting the hardware step code.</returns>
    public static byte[] GetStepCodeCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoRdStepCode);

    /// <summary>
    /// ESP3 CO_WR_RESET (0x02) command frame.
    /// </summary>
    /// <remarks>
    /// Delegates to <see cref="Esp3Codec.BuildCommonCommand"/> to build a reboot request frame.
    /// </remarks>
    /// <returns>The raw ESP3 frame bytes instructing the transceiver to reset.</returns>
    public static byte[] ResetCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoWrReset);

    /// <summary>
    /// ESP3 CO_WR_MODE (0x1C) command frame (0x00 = ERP1, 0x01 = ERP2).
    /// </summary>
    /// <remarks>
    /// Packs the single <paramref name="mode"/> byte into an ESP3 Common Command frame.
    /// </remarks>
    /// <param name="mode">Mode byte: <c>0x00</c> for ERP1 or <c>0x01</c> for ERP2.</param>
    /// <returns>The raw ESP3 frame bytes configuring the transceiver radio mode.</returns>
    public static byte[] SetModeCommand(byte mode) =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoWrMode, new[] { mode });

    /// <summary>
    /// Maps an EnOcean <c>CO_RD_FREQUENCY_INFO</c> frequency code byte to a human-readable band string.
    /// </summary>
    /// <remarks>
    /// Covers sub-GHz EnOcean bands (315, 868.3, 902.875, 925, 928 MHz) as well as 2.4 GHz.
    /// </remarks>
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
    /// <remarks>
    /// Translates the protocol code byte into <c>"ERP1"</c>, <c>"ERP2"</c>, <c>"802.15.4"</c>,
    /// <c>"Bluetooth"</c>, or <c>"Long Range"</c>.
    /// </remarks>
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
    /// <remarks>
    /// First checks explicit model tokens in the combined firmware/USB strings (most specific tokens first),
    /// then falls back to inferring the model from frequency and protocol, and finally returns
    /// <see cref="EnOceanDeviceFamily.GenericEsp3"/> or <see cref="EnOceanDeviceFamily.Unknown"/>.
    /// </remarks>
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

