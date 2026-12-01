// ============================================================================
// File: Esp3ReturnCode.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the Esp3ReturnCode enum representing the status byte returned as
//   Data[0] in every ESP3 RESPONSE packet (PacketType 0x02).
//
// Everyday Analogy:
//   When you ask the EnOcean USB dongle to do something (like "tell me your
//   firmware version" or "switch to ERP2 mode"), it sends back a short receipt
//   stamp: "Ok" (0x00), "WrongParam" (0x03), "NotSupported" (0x02), and so on.
//   Esp3ReturnCode gives friendly names to those numeric receipt stamps.
//
// C# Language Notes for Beginners:
//   - "public enum Esp3ReturnCode : byte": Maps each 1-byte wire status code
//     to a readable C# identifier.
// ============================================================================

namespace UARTLib;

/// <summary>
/// EnOcean ESP3 RESPONSE packet return codes.
/// </summary>
/// <remarks>
/// Appears as the first data byte (<c>Data[0]</c>) in <see cref="Esp3PacketType.Response"/>
/// packets emitted by the EnOcean transceiver after receiving a host command.
/// </remarks>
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
