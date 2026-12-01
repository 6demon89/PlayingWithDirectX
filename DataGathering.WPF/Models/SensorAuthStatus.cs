// ============================================================================
// File: SensorAuthStatus.cs
// Purpose: Defines the security/authentication state of an incoming BLE
//          sensor packet so the UI can show whether a sensor is unencrypted,
//          encrypted with a missing key, or successfully authenticated.
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Indicates the cryptographic authentication state of a BLE sensor's telegrams.
/// C# syntax note: <c>: byte</c> tells C# to store this <c>enum</c> using a single
/// 8-bit unsigned byte (0–255) instead of a 32-bit <c>int</c>, saving memory in structs.
/// </summary>
public enum SensorAuthStatus : byte
{
    /// <summary>The sensor broadcasts plain, unencrypted advertisements.</summary>
    Unencrypted = 0,

    /// <summary>The packet is encrypted/authenticated, but no matching security key is configured.</summary>
    MissingKey = 1,

    /// <summary>The packet's cryptographic signature was verified using a configured security key.</summary>
    Authenticated = 2
}

