// ============================================================================
// File: EnOceanDongleDevice.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the EnOceanDongleDevice class, a specialized metadata model for
//   an EnOcean USB transceiver dongle (such as USB 300, USB 515, or TCM 515)
//   extending ConnectedUartDevice with EnOceanDeviceFamily classification.
//
// Everyday Analogy:
//   If ConnectedUartDevice is a generic passport for any USB-to-serial cable,
//   then EnOceanDongleDevice is the specialized "EnOcean Radio Operator"
//   badge stapled onto that passport—adding the exact EnOcean hardware model
//   family (like USB 515 or TCM 515) and a clean one-line summary for logs.
//
// C# Language Notes for Beginners:
//   - ": ConnectedUartDevice": Inheritance—EnOceanDongleDevice automatically
//     gains every property defined in ConnectedUartDevice.
//   - ": base(serialNumber)": Calls the parent ConnectedUartDevice constructor
//     so SerialNumber is initialized cleanly.
//   - "override string ToString()": Replaces the default Object.ToString()
//     output with a readable summary of the dongle's key properties.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Specialized metadata model for an EnOcean USB transceiver dongle (inherits all generic UART fields).
/// </summary>
/// <remarks>
/// Adds <see cref="DeviceFamily"/> classification and a diagnostic <see cref="ToString"/> summary
/// on top of <see cref="ConnectedUartDevice"/>.
/// </remarks>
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
    /// <remarks>
    /// Passes <paramref name="serialNumber"/> directly to <see cref="ConnectedUartDevice(string)"/>.
    /// </remarks>
    /// <param name="serialNumber">The FTDI USB serial number of the EnOcean dongle.</param>
    // C# note: ": base(serialNumber)" passes serialNumber up to the parent ConnectedUartDevice constructor.
    public EnOceanDongleDevice(string serialNumber) : base(serialNumber)
    {
    }

    /// <summary>
    /// Formats a single-line summary of the EnOcean dongle for logs and UI labels.
    /// </summary>
    /// <remarks>
    /// Uses <see cref="ConnectedUartDevice.DeviceFamilyName"/> when available, falling back to
    /// <see cref="DeviceFamily"/> otherwise.
    /// </remarks>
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
