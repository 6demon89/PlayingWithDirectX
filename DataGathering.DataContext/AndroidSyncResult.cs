// ============================================================================
// File: DataGathering.DataContext/AndroidSyncResult.cs
// Purpose: Defines the AndroidSyncResult immutable record, which acts like a
//          stamped delivery receipt returned after processing an Android
//          phone's JSON batch of BLE advertisements.
// Solution Role: Returned by HttpSyncServer.ProcessSyncPayloadAsync so the
//                HTTP response can tell the phone which record IDs are safely
//                stored in SQLite.
// C# Keywords: namespace, public, sealed, record, bool, IReadOnlyList&lt;long&gt;, int, string?.
// ============================================================================

namespace DataGathering.DataContext;

/// <summary>
/// Represents the outcome of processing one Android JSON sync payload.
/// </summary>
/// <remarks>
/// A <c>record</c> is a compact, immutable C# reference type ideal for returning structured results
/// (like a signed warehouse receipt); <c>sealed</c> prevents other classes from inheriting from it.
/// </remarks>
/// <param name="IsValid"><c>true</c> if the JSON payload was a valid array; otherwise <c>false</c>.</param>
/// <param name="VerifiedIds">IDs of records that are confirmed stored (newly inserted or already present as duplicates) so the Android phone can safely mark them synced.</param>
/// <param name="InsertedCount">Number of genuinely new <c>BleAdvertisement</c> rows inserted into SQLite.</param>
/// <param name="Error">Optional human-readable error message when <c>IsValid</c> is <c>false</c>.</param>
public sealed record AndroidSyncResult(bool IsValid, IReadOnlyList<long> VerifiedIds, int InsertedCount, string? Error = null);
