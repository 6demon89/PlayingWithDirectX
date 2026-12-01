// ============================================================================
// File: FakeEnOceanProfile.cs
// Role in UART / EnOcean Hardware Test Layer:
//   Provides preset "identity cards" (USB serial number, FTDI silicon model,
//   firmware/API versions, Base ID, radio frequency band, and ERP1/ERP2
//   protocol support) for simulated EnOcean USB dongles in unit tests.
//   Think of it as a catalog of virtual hardware models (USB 300, USB 300U,
//   USB 300C, USB 300DB, USB 310, USB 400J, USB 500U, USB 515, EOP 350, or a
//   non-EnOcean adapter) that FakeEnOceanFtdiDevice uses to behave like real
//   dongles without plugging in physical USB hardware.
//
// C# Keywords Used Here:
//   - "internal sealed class": Visible only within this assembly (and
//     friend assemblies via InternalsVisibleTo) and cannot be inherited.
//   - "init": Property accessor allowing values to be set only during object
//     initialization ("new() { ... }") so shared profiles stay immutable.
//   - "static": Factory methods like Usb515() can be called on the class
//     directly without creating a helper instance first.
// ============================================================================

using FTD2XX_NET;

namespace UARTLib.Tests;

/// <summary>
/// Describes the simulated firmware, FTDI chip identity, radio band, and capabilities
/// of a virtual EnOcean dongle used in unit and integration tests.
/// </summary>
/// <remarks>
/// C# syntax note: <see langword="internal"/> limits visibility to this test assembly
/// (and assemblies granted <c>InternalsVisibleTo</c>), and <see langword="sealed"/>
/// prevents other classes from inheriting from it.
/// </remarks>
internal sealed class FakeEnOceanProfile
{
    // `{ get; init; }` means the property can be set when creating the object (`new() { ... }`),
    // but becomes read-only afterward so tests cannot accidentally mutate shared profile settings.

    /// <summary>Simulated FTDI USB serial number (e.g. "FTUSB300").</summary>
    public string SerialNumber { get; init; } = "FT300001";
    /// <summary>Simulated USB product description reported by the FTDI driver.</summary>
    public string FtdiDescription { get; init; } = "EnOcean USB 300 DB";
    /// <summary>Simulated FTDI silicon chip model (e.g. FT232R or X-Series).</summary>
    public FTDI.FT_DEVICE DeviceType { get; init; } = FTDI.FT_DEVICE.FT_DEVICE_232R;
    /// <summary>4-byte firmware application version returned by CO_RD_VERSION.</summary>
    public byte[] AppVersion { get; init; } = { 2, 15, 0, 0 };
    /// <summary>4-byte ESP3 API version returned by CO_RD_VERSION.</summary>
    public byte[] ApiVersion { get; init; } = { 2, 6, 3, 0 };
    /// <summary>4-byte unique EnOcean chip ID (EURID).</summary>
    public byte[] ChipId { get; init; } = { 0x05, 0x12, 0x34, 0x56 };
    /// <summary>4-byte hardware chip version bytes.</summary>
    public byte[] ChipVersion { get; init; } = { 0x45, 0x4F, 0x01, 0x03 };
    /// <summary>ASCII application name returned in bytes 17..32 of CO_RD_VERSION.</summary>
    public string AppDescription { get; init; } = "GATEWAYCTRL";
    /// <summary>Whether this simulated firmware supports CO_RD_FREQUENCY_INFO (0x25).</summary>
    public bool SupportsFrequencyInfo { get; init; } = true;
    /// <summary>Frequency code returned in CO_RD_FREQUENCY_INFO (0x01 = 868.3 MHz).</summary>
    public byte FrequencyCode { get; init; } = 0x01; // 868.3 MHz
    /// <summary>Air protocol code returned in CO_RD_FREQUENCY_INFO (0x00 = ERP1, 0x01 = ERP2).</summary>
    public byte ProtocolCode { get; init; } = 0x00;  // ERP1
    /// <summary>Whether this simulated firmware supports CO_RD_IDBASE.</summary>
    public bool SupportsIdBase { get; init; } = true;
    /// <summary>4-byte Base ID returned by CO_RD_IDBASE.</summary>
    public byte[] BaseId { get; init; } = { 0xFF, 0xAA, 0xBB, 0x00 };
    /// <summary>Remaining Base ID write cycles returned in CO_RD_IDBASE optional data.</summary>
    public byte RemainingBaseIdWrites { get; init; } = 10;
    /// <summary>If <see langword="false"/>, the fake device behaves like a non-EnOcean FTDI serial adapter and ignores ESP3 probes.</summary>
    public bool IsEnOceanDevice { get; init; } = true;

    // The `static` factory methods below use C# expression-bodied syntax (`=> new() { ... }`),
    // where `new()` infers the return type `FakeEnOceanProfile`.

    /// <summary>Creates a simulated classic EnOcean USB 300 (868.3 MHz ERP1, no CO_RD_FREQUENCY_INFO support).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    /// <returns>A configured <see cref="FakeEnOceanProfile"/> representing a USB 300 dongle.</returns>
    public static FakeEnOceanProfile Usb300(string serial = "FTUSB300") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 300",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_232R,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = false, // Classic USB 300 / TCM 310 returns RET_NOT_SUPPORTED to 0x25
        ChipId = new byte[] { 0x01, 0xA0, 0xB1, 0xC2 },
        BaseId = new byte[] { 0xFF, 0x80, 0x00, 0x00 }
    };

    /// <summary>Creates a simulated EnOcean USB 300U (902.875 MHz North America, ERP1).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    /// <returns>A configured <see cref="FakeEnOceanProfile"/> representing a USB 300U dongle.</returns>
    public static FakeEnOceanProfile Usb300U(string serial = "FTUSB300U") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 300U",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_232R,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x02, // 902.875 MHz
        ProtocolCode = 0x00   // ERP1
    };

    /// <summary>Creates a simulated EnOcean USB 300C (315 MHz, ERP1).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    /// <returns>A configured <see cref="FakeEnOceanProfile"/> representing a USB 300C dongle.</returns>
    public static FakeEnOceanProfile Usb300C(string serial = "FTUSB300C") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 300C",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_232R,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x00, // 315 MHz
        ProtocolCode = 0x00   // ERP1
    };

    /// <summary>Creates a simulated EnOcean USB 300DB (868.3 MHz ERP1 on FTDI X-Series chip).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    /// <returns>A configured <see cref="FakeEnOceanProfile"/> representing a USB 300DB dongle.</returns>
    public static FakeEnOceanProfile Usb300Db(string serial = "FTUSB300DB") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "USB 300DB",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x01,
        ProtocolCode = 0x00
    };

    /// <summary>Creates a simulated EnOcean USB 310 / TCM 310 (868.3 MHz ERP1).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    /// <returns>A configured <see cref="FakeEnOceanProfile"/> representing a USB 310 dongle.</returns>
    public static FakeEnOceanProfile Usb310(string serial = "FTUSB310") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 310",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
        AppDescription = "TCM310",
        SupportsFrequencyInfo = false
    };

    /// <summary>Creates a simulated EnOcean USB 400J (928 MHz Japan, ERP2).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    /// <returns>A configured <see cref="FakeEnOceanProfile"/> representing a USB 400J dongle.</returns>
    public static FakeEnOceanProfile Usb400J(string serial = "FTUSB400J") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 400J",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x04, // 928 MHz
        ProtocolCode = 0x01   // ERP2
    };

    /// <summary>Creates a simulated EnOcean USB 500U (902.875 MHz North America, ERP2).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    /// <returns>A configured <see cref="FakeEnOceanProfile"/> representing a USB 500U dongle.</returns>
    public static FakeEnOceanProfile Usb500U(string serial = "FTUSB500U") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 500U",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
        AppDescription = "TCM515",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x02, // 902.875 MHz
        ProtocolCode = 0x01   // ERP2
    };

    /// <summary>Creates a simulated EnOcean USB 515 (868.3 MHz, ERP2).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    /// <returns>A configured <see cref="FakeEnOceanProfile"/> representing a USB 515 dongle.</returns>
    public static FakeEnOceanProfile Usb515(string serial = "FTUSB515") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 515",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
        AppDescription = "TCM515",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x01, // 868.3 MHz
        ProtocolCode = 0x01   // ERP2
    };

    /// <summary>Creates a simulated EnOcean EOP 350 programmer board (FT2232H, 868.3 MHz ERP1).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    /// <returns>A configured <see cref="FakeEnOceanProfile"/> representing an EOP 350 programmer board.</returns>
    public static FakeEnOceanProfile Eop350(string serial = "FTEOP350A") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean EOP 350",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_2232H,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x01,
        ProtocolCode = 0x00
    };

    /// <summary>Creates a simulated generic non-EnOcean FTDI serial adapter that does not answer ESP3 probes.</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    /// <returns>A configured <see cref="FakeEnOceanProfile"/> representing a non-EnOcean serial adapter.</returns>
    public static FakeEnOceanProfile NonEnOcean(string serial = "FTOTHER01") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "Generic Serial Adapter",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_232R,
        IsEnOceanDevice = false
    };
}
