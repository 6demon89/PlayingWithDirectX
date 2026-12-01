// ============================================================================
// File: Esp3EventCode.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the Esp3EventCode enum representing unsolicited event notification
//   codes (Data[0]) inside ESP3 Event packets (PacketType 0x04).
//
// Everyday Analogy:
//   While Response packets are replies to questions you asked the dongle,
//   Event packets are unprompted doorbell rings from the dongle itself:
//   "I just finished booting up (CoReady)", "I finished transmitting your
//   radio message (CoTxDone)", or "I hit my radio duty-cycle limit".
//   Esp3EventCode names all of those unprompted alert codes.
//
// C# Language Notes for Beginners:
//   - "public enum Esp3EventCode : byte": Stores each event code as a 1-byte
//     unsigned number matching Data[0] of an ESP3 Event frame.
// ============================================================================

namespace UARTLib;

/// <summary>
/// EnOcean ESP3 Event codes (PacketType = 0x04).
/// </summary>
/// <remarks>
/// Sent asynchronously by the transceiver in <see cref="Esp3PacketType.Event"/> frames to report
/// lifecycle transitions, transmission results, duty-cycle warnings, or Smart Ack activity.
/// </remarks>
public enum Esp3EventCode : byte
{
    /// <summary>Smart Ack sensor failed to reclaim a mailbox slot.</summary>
    SaReclaimNotSuccessful = 0x01,
    /// <summary>Smart Ack postmaster asks the host to confirm a sensor learn request.</summary>
    SaConfirmLearn = 0x02,
    /// <summary>Smart Ack learn acknowledgment sent to the sensor.</summary>
    SaLearnAck = 0x03,
    /// <summary>Transceiver finished booting/resetting and is ready for commands.</summary>
    CoReady = 0x04,
    /// <summary>Secure device event notification.</summary>
    CoEventSecureDevices = 0x05,
    /// <summary>Radio duty-cycle transmission limit reached or updated.</summary>
    CoDutyCycleLimit = 0x06,
    /// <summary>Queued radio transmission failed.</summary>
    CoTransmitFailed = 0x07,
    /// <summary>Radio transmission completed.</summary>
    CoTxDone = 0x08,
    /// <summary>Secure learn mode timed out or was disabled.</summary>
    CoLearnModeDisabled = 0x09
}
