// ============================================================================
// File: EnOceanCommonCommand.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the EnOceanCommonCommand enum listing all ESP3 Common Command
//   opcodes (PacketType 0x05) used to configure or query an EnOcean USB dongle.
//
// Everyday Analogy:
//   Think of EnOceanCommonCommand as the remote-control button directory for
//   your EnOcean USB stick: button 0x03 asks "What is your firmware version?",
//   button 0x08 asks "What is your Base ID?", button 0x02 says "Reboot", and
//   button 0x1C switches between classic ERP1 and compact ERP2 radio modes.
//
// C# Language Notes for Beginners:
//   - "public enum EnOceanCommonCommand : byte": Stores each command code as
//     a single byte so it can be placed directly at Data[0] of an ESP3
//     CommonCommand frame.
// ============================================================================

namespace UARTLib;

/// <summary>
/// EnOcean ESP3 Common Command codes (PacketType = 0x05).
/// </summary>
/// <remarks>
/// Sent as <c>Data[0]</c> inside <see cref="Esp3PacketType.CommonCommand"/> frames to query
/// hardware metadata, manage radio filters, configure repeater/security settings, or reset the dongle.
/// </remarks>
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
