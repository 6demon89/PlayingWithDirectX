// ============================================================================
// File: EnOceanDongleDevice.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the data model classes that describe a connected USB-to-serial
//   (FTDI UART) hardware device and, more specifically, an EnOcean USB dongle
//   (such as USB 300, USB 515, or TCM 515) once its firmware version, radio
//   frequency, and IDs have been probed over the serial link.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Generic FTDI USB-UART device metadata populated by protocol probing and JSON identification rules.
/// </summary>
/// <remarks>
/// Holds everything the application discovers about a plugged-in USB-to-serial adapter:
/// its USB serial number, active protocol, firmware/chip version strings, radio IDs, and extra metadata.
/// </remarks>
public class ConnectedUartDevice
{
    /// <summary>
    /// Gets or sets the unique USB serial number programmed into the FTDI chip (for example, "FT123456").
    /// </summary>
    // C# note: "{ get; set; }" creates a read/write auto-property.
    public string SerialNumber { get; set; }

    /// <summary>
    /// Gets or sets the identifier of the matched JSON protocol definition (for example, "enocean-esp3").
    /// </summary>
    public string ProtocolId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the human-readable name of the matched communication protocol.
    /// </summary>
    public string ProtocolName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the display name of the hardware family (for example, "USB 300" or "USB 515").
    /// </summary>
    public string DeviceFamilyName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the list of radio/serial protocol names supported by this device (for example, ERP1, ERP2).
    /// </summary>
    public string[] SupportedCommunicationProtocols { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Gets or sets a value indicating whether the UART connection to the device is currently open.
    /// </summary>
    public bool IsConnected { get; set; }

    /// <summary>
    /// Gets or sets the radio operating frequency band reported by the dongle (for example, "868.3 MHz").
    /// </summary>
    public string Frequency { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the active radio telegram protocol reported by the dongle (for example, "ERP1" or "ERP2").
    /// </summary>
    public string Protocol { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets extra diagnostic information retrieved from the serial device during probing.
    /// </summary>
    public string AdditionalSerialDeviceInfo { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the firmware's 16-byte application description string (from ESP3 CO_RD_VERSION).
    /// </summary>
    public string AppDescription { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the friendly application name derived for the device.
    /// </summary>
    public string AppName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the firmware application version (formatted as major.minor.patch.build).
    /// </summary>
    public string AppVersion { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the ESP3 API version implemented by the transceiver firmware.
    /// </summary>
    public string ApiVersion { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the EnOcean transceiver chip ID / hardware version string.
    /// </summary>
    public string ChipVersion { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the factory-assigned EnOcean Unique Radio Identifier (EURID) in hex.
    /// </summary>
    public string EurID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the configurable 4-byte Base ID used when transmitting virtual sensor telegrams.
    /// </summary>
    public string BaseId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how many times the Base ID can still be rewritten in flash memory, or <c>null</c> if unknown.
    /// </summary>
    // C# note: "byte?" means a nullable byte (either a number 0..255 or null when no value is available).
    public byte? RemainingBaseIdWrites { get; set; }

    /// <summary>
    /// Gets or sets the USB product description string reported by the FTDI chip driver.
    /// </summary>
    public string FtdiDescription { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the FTDI chip model name (for example, FT_DEVICE_232R or FT_DEVICE_X_SERIES).
    /// </summary>
    public string FtdiDeviceType { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the device passed protocol support and validation checks.
    /// </summary>
    public bool Supported { get; set; }

    /// <summary>
    /// Gets a case-insensitive key/value dictionary for storing additional protocol-specific metadata fields.
    /// </summary>
    // C# note: "{ get; }" without "set" means the dictionary reference is read-only, though entries inside it can be added.
    public Dictionary<string, string> Metadata { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new <see cref="ConnectedUartDevice"/> with the specified USB serial number.
    /// </summary>
    /// <param name="serialNumber">The FTDI USB serial number identifying this hardware unit.</param>
    public ConnectedUartDevice(string serialNumber)
    {
        // C# note: "??" (null-coalescing operator) falls back to string.Empty if serialNumber is null.
        SerialNumber = serialNumber ?? string.Empty;
    }
}

/// <summary>
/// Specialized metadata model for an EnOcean USB transceiver dongle (inherits all generic UART fields).
/// </summary>
// C# note: ": ConnectedUartDevice" means EnOceanDongleDevice inherits every property from ConnectedUartDevice.
public class EnOceanDongleDevice : ConnectedUartDevice
{
    /// <summary>
    /// Gets or sets the classified EnOcean hardware family (such as Usb300, Usb515, or Tcm515).
    /// </summary>
    public EnOceanDeviceFamily DeviceFamily { get; set; } = EnOceanDeviceFamily.Unknown;

    /// <summary>
    /// Initializes a new <see cref="EnOceanDongleDevice"/> for the given FTDI USB serial number.
    /// </summary>
    /// <param name="serialNumber">The FTDI USB serial number of the EnOcean dongle.</param>
    // C# note: ": base(serialNumber)" passes serialNumber up to the parent ConnectedUartDevice constructor.
    public EnOceanDongleDevice(string serialNumber) : base(serialNumber)
    {
    }

    /// <summary>
    /// Formats a single-line summary of the EnOcean dongle for logs and UI labels.
    /// </summary>
    /// <returns>A readable string containing app name, serial, family, EURID, Base ID, frequency, protocol, and version.</returns>
    // C# note: "override" replaces the default Object.ToString() behavior with a custom summary string.
    public override string ToString()
    {
        // Prefer the protocol-supplied family name if present; otherwise fall back to the enum name.
        string family = string.IsNullOrEmpty(DeviceFamilyName) ? DeviceFamily.ToString() : DeviceFamilyName;

        // C# note: $"..." is an interpolated string that embeds variable values inside {braces}.
        return $"{AppName} (Serial={SerialNumber}, Family={family}, EurID={EurID}, BaseId={BaseId}, Freq={Frequency}, Proto={Protocol}, AppVer={AppVersion})";
    }
}
