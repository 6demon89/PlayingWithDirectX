// ============================================================================
// File: EnOceanSenderConfigRecord.cs
// Purpose: Defines an immutable snapshot record representing one saved EnOcean
//          sender's configuration row in SQLite (Sender ID, friendly alias,
//          assigned EEP profile, selection checkbox state, notes, and timestamp).
// C# keywords used:
//   - "public sealed record": an immutable, non-inheritable data carrier whose
//     constructor parameters automatically become read-only properties with
//     built-in value equality.
//   - "string?": nullable string when an optional field (Alias, Notes, EEP) is unset.
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Persisted configuration record for a known EnOcean sender device stored in SQLite.
/// </summary>
/// <remarks>
/// <c>public sealed record</c> defines an immutable reference type with concise positional
/// constructor properties and value-based equality.
/// </remarks>
/// <param name="SenderId">Normalized uppercase hexadecimal EnOcean sender ID.</param>
/// <param name="Alias">Optional friendly user-assigned name for the sensor.</param>
/// <param name="EepProfileId">Optional EnOcean Equipment Profile (EEP) code (e.g., "A5-02-05") used to decode payloads.</param>
/// <param name="IsSelected">Whether this sender is currently checked/selected for display or charting.</param>
/// <param name="Notes">Optional free-form user notes about this sensor.</param>
/// <param name="UpdatedAtUtc">UTC timestamp when this configuration row was last modified.</param>
public sealed record EnOceanSenderConfigRecord(
    string SenderId,
    string? Alias,
    string? EepProfileId,
    bool IsSelected,
    string? Notes,
    DateTime UpdatedAtUtc);
