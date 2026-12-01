// ============================================================================
// File: StoredUartChunk.cs
// Purpose: Represents one raw binary UART byte chunk captured from an EnOcean
//          USB/FTDI transceiver dongle and persisted in the local SQLite database.
//          Think of it like an unopened envelope waiting to be parsed into ESP3
//          radio frames during history replay.
// C# keywords used:
//   - "public sealed record": immutable, non-inheritable value-oriented class
//     whose constructor parameters become public read-only properties.
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Represents one raw UART byte chunk captured from an EnOcean ESP3 dongle and stored in the database.
/// </summary>
/// <remarks>
/// Storing raw byte chunks lets the app re-decode historical traffic later if the user
/// assigns or changes a sensor's EEP profile.
/// </remarks>
/// <param name="Id">Unique database primary key ID.</param>
/// <param name="SerialNumber">Hardware serial number of the USB/FTDI dongle that received the bytes.</param>
/// <param name="RawData">Raw ESP3 binary packet bytes.</param>
/// <param name="ReceivedAtUtc">UTC timestamp when the chunk was captured.</param>
public sealed record StoredUartChunk(
    int Id,
    string SerialNumber,
    byte[] RawData,
    DateTime ReceivedAtUtc);
