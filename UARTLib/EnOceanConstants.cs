namespace UARTLib;

public static class ConverterHelper
{
    public static uint ConvertBytesToUint(byte[] bytes)
    {
        if (bytes is null)
            throw new ArgumentNullException(nameof(bytes), "Provided arguments are empty.");
        if (bytes.Length != 4)
            throw new ArgumentException("Byte array length must be exactly 4.", nameof(bytes));

        return (uint)((bytes[0]) | (bytes[1] << 8) | (bytes[2] << 16) | (bytes[3] << 24));
    }

    public static uint ConvertBytesToUintBigEndian(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 4)
            throw new ArgumentException("Byte span length must be exactly 4.", nameof(bytes));

        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }
}

/// <summary>
/// EnOcean Serial Protocol 3 (ESP3) packet types.
/// </summary>
public enum Esp3PacketType : byte
{
    RadioErp1 = 0x01,
    Response = 0x02,
    RadioSubTel = 0x03,
    Event = 0x04,
    CommonCommand = 0x05,
    SmartAckCommand = 0x06,
    RemoteManCommand = 0x07,
    RadioMessage = 0x09,
    RadioErp2 = 0x0A,
    ConfigCommand = 0x0B,
    CommandAccepted = 0x0C,
    Radio802154 = 0x10,
    Command24 = 0x11
}

/// <summary>
/// EnOcean ESP3 RESPONSE packet return codes.
/// </summary>
public enum Esp3ReturnCode : byte
{
    Ok = 0x00,
    Error = 0x01,
    NotSupported = 0x02,
    WrongParam = 0x03,
    OperationDenied = 0x04,
    LockSet = 0x05,
    BufferTooSmall = 0x06,
    NoFreeBuffer = 0x07
}

/// <summary>
/// EnOcean ESP3 Common Command codes (PacketType = 0x05).
/// </summary>
public enum EnOceanCommonCommand : byte
{
    CoWrSleep = 0x01,
    CoWrReset = 0x02,
    CoRdVersion = 0x03,
    CoRdSysLog = 0x04,
    CoWrSysLog = 0x05,
    CoWrBist = 0x06,
    CoWrIdBase = 0x07,
    CoRdIdBase = 0x08,
    CoWrRepeater = 0x09,
    CoRdRepeater = 0x0A,
    CoWrFilterAdd = 0x0B,
    CoWrFilterDel = 0x0C,
    CoWrFilterDelAll = 0x0D,
    CoWrFilterEnable = 0x0E,
    CoRdFilter = 0x0F,
    CoWrWaitMaturity = 0x10,
    CoWrSubtel = 0x11,
    CoWrMem = 0x12,
    CoRdMem = 0x13,
    CoRdMemAddress = 0x14,
    CoRdSecurity = 0x15,
    CoWrSecurity = 0x16,
    CoWrLearnMode = 0x17,
    CoRdLearnMode = 0x18,
    CoWrSecureDeviceAdd = 0x19,
    CoWrSecureDeviceDel = 0x1A,
    CoRdSecureDeviceByIndex = 0x1B,
    CoWrMode = 0x1C,
    CoRdNumSecureDevices = 0x1D,
    CoRdSecureDeviceById = 0x1E,
    CoWrSecureDeviceAddPsk = 0x1F,
    CoWrSecureDeviceSendTeachIn = 0x20,
    CoWrTemporaryRlcWindow = 0x21,
    CoRdSecureDevicePsk = 0x22,
    CoRdDutyCycleLimit = 0x23,
    CoSetBaudrate = 0x24,
    CoRdFrequencyInfo = 0x25,
    CoRdStepCode = 0x27,
    CoWrReManCode = 0x2E,
    CoWrStartupDelay = 0x2F,
    CoWrReManRepeating = 0x30,
    CoRdReManRepeating = 0x31,
    CoSetNoiseThreshold = 0x32,
    CoGetNoiseThreshold = 0x33
}

/// <summary>
/// Recognized EnOcean USB transceiver device families.
/// </summary>
public enum EnOceanDeviceFamily
{
    Unknown = 0,
    Usb300,
    Usb300U,
    Usb300C,
    Usb300Db,
    Usb310,
    Usb400J,
    Usb500U,
    Usb515,
    Tcm310,
    Tcm515,
    Eop350,
    GenericEsp3
}

public static class EnOceanConstants
{
    public const byte SyncByte = 0x55;
    public const uint DefaultBaudRate = 57600;
    public const byte DefaultLatencyMs = 2;
    public const uint DefaultReadTimeoutMs = 200;
    public const uint DefaultWriteTimeoutMs = 200;
    public const string FtdiVendorIdToken = "VID_0403";

    /// <summary>
    /// ESP3 CO_RD_VERSION (0x03) command frame supported by all EnOcean ESP3 USB devices.
    /// </summary>
    public static byte[] InitCommand() => new byte[]
    {
        0x55, 0x00, 0x01, 0x00, 0x05, 0x70, 0x03, 0x09
    };

    /// <summary>
    /// ESP3 CO_RD_FREQUENCY_INFO (0x25) command frame supported by modern EnOcean USB devices (TCM515/USB515/USB500U/USB400J/etc.).
    /// </summary>
    public static byte[] GetVersionCommand() => new byte[]
    {
        0x55, 0x00, 0x01, 0x00, 0x05, 0x70, 0x25, 0xFB
    };

    /// <summary>
    /// ESP3 CO_RD_IDBASE (0x08) command frame.
    /// </summary>
    public static byte[] GetIdBaseCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoRdIdBase);

    /// <summary>
    /// ESP3 CO_RD_DUTYCYCLE_LIMIT (0x23) command frame.
    /// </summary>
    public static byte[] GetDutyCycleLimitCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoRdDutyCycleLimit);

    /// <summary>
    /// ESP3 CO_RD_STEP_CODE (0x27) command frame.
    /// </summary>
    public static byte[] GetStepCodeCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoRdStepCode);

    /// <summary>
    /// ESP3 CO_WR_RESET (0x02) command frame.
    /// </summary>
    public static byte[] ResetCommand() =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoWrReset);

    /// <summary>
    /// ESP3 CO_WR_MODE (0x1C) command frame (0x00 = ERP1, 0x01 = ERP2).
    /// </summary>
    public static byte[] SetModeCommand(byte mode) =>
        Esp3Codec.BuildCommonCommand(EnOceanCommonCommand.CoWrMode, new[] { mode });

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
    public static EnOceanDeviceFamily IdentifyDeviceFamily(
        string? appDescription,
        string? ftdiDescription,
        string? frequency,
        string? protocol)
    {
        string combined = $"{appDescription} {ftdiDescription}".ToUpperInvariant();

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

        if (!string.IsNullOrWhiteSpace(appDescription))
            return EnOceanDeviceFamily.GenericEsp3;

        return EnOceanDeviceFamily.Unknown;
    }
}

