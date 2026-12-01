// ============================================================================
// File: Esp3FilterKind.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the Esp3FilterKind enum specifying whether a matching ESP3 hardware
//   radio filter blocks or allows packets for host delivery or repeating.
//
// Everyday Analogy:
//   Once Esp3FilterType picks *what* to look at (for example, Sender ID
//   01:02:03:04), Esp3FilterKind decides *what action* to take when it matches:
//   "Block it from the PC", "Allow (whitelist) it to the PC", "Don't repeat
//   it", or "Repeat it".
//
// C# Language Notes for Beginners:
//   - "public enum Esp3FilterKind : byte": Stores the 1-byte ESP3 filter
//     action code (0x00, 0x80, 0x40, 0xC0) sent in CO_WR_FILTER_ADD.
// ============================================================================

namespace UARTLib;

/// <summary>
/// EnOcean ESP3 Filter apply rules.
/// </summary>
/// <remarks>
/// Passed to <see cref="Esp3CommandFactory.AddFilter"/> to control whether matching telegrams
/// are blocked or whitelisted for host forwarding or radio repeating.
/// </remarks>
public enum Esp3FilterKind : byte
{
    /// <summary>Block matching radio telegrams from reaching the host.</summary>
    BlockRadio = 0x00,
    /// <summary>Allow (whitelist) matching radio telegrams to reach the host.</summary>
    ApplyRadio = 0x80,
    /// <summary>Block matching telegrams from being repeated.</summary>
    BlockRepeating = 0x40,
    /// <summary>Allow matching telegrams to be repeated.</summary>
    ApplyRepeating = 0xC0
}
