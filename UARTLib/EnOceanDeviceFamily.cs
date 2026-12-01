// ============================================================================
// File: EnOceanDeviceFamily.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the EnOceanDeviceFamily enum classifying recognized EnOcean USB
//   dongle and transceiver module hardware models (USB 300, USB 515, TCM 515, etc.).
//
// Everyday Analogy:
//   EnOcean makes different USB sticks for different countries and radio
//   generations—868 MHz in Europe (USB 300 / USB 515), 902 MHz in North
//   America (USB 300U / USB 500U), 928 MHz in Japan (USB 400J), and 315 MHz
//   (USB 300C). EnOceanDeviceFamily is the model-badge list used after probing
//   a plugged-in stick.
//
// C# Language Notes for Beginners:
//   - "public enum EnOceanDeviceFamily": A standard 32-bit integer enum
//     (starting at Unknown = 0) used in C# model classes and switch statements.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Recognized EnOcean USB transceiver device families.
/// </summary>
/// <remarks>
/// Determined by <see cref="EnOceanConstants.IdentifyDeviceFamily"/> from firmware application
/// descriptions, FTDI USB strings, RF band, and active radio protocol.
/// </remarks>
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
