// ============================================================================
// File: SenderAliasSaveResult.cs
// Purpose: Defines the result object returned after attempting to save or rename
//          an EnOcean sender's friendly alias, carrying success/failure status
//          and optional conflict details if another sender already owns that name.
// C# keywords used:
//   - "public sealed record": immutable, non-inheritable data-transfer record
//     with positional properties and default parameter values (= null).
//   - "string?": nullable string because error messages are absent on success.
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Result returned when attempting to save or rename a sender's friendly alias,
/// reporting conflicts if another sender already uses that alias.
/// </summary>
/// <remarks>
/// Returning a typed result record instead of throwing exceptions for expected validation
/// conflicts makes UI error handling clean and predictable.
/// </remarks>
/// <param name="Success"><c>true</c> if the alias was saved; <c>false</c> if validation or uniqueness failed.</param>
/// <param name="ErrorMessage">Optional human-readable explanation when <paramref name="Success"/> is <c>false</c>.</param>
/// <param name="ConflictingSenderId">Optional ID of the other sender that already owns the requested alias.</param>
public sealed record SenderAliasSaveResult(
    bool Success,
    string? ErrorMessage = null,
    string? ConflictingSenderId = null);
