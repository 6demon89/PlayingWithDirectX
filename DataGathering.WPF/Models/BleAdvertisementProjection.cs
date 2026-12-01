// ============================================================================
// File: BleAdvertisementProjection.cs
// Purpose: Lightweight read-only data transfer model representing one raw
//          Bluetooth Low Energy (BLE) advertisement packet loaded from storage
//          before its sensor values (temperature, humidity, etc.) are decoded.
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Represents a minimal projection (selected columns) of a stored BLE advertisement packet.
/// C# syntax note: <c>public readonly record struct</c> creates an immutable, stack-friendly
/// value type with automatic value equality and constructor parameters declared inline.
/// </summary>
/// <param name="Id">Unique database row identifier for the stored advertisement.</param>
/// <param name="ReceivedAt">Timestamp when the advertisement packet was received.</param>
/// <param name="DeviceAddress">
/// Bluetooth MAC/device address of the sensor (nullable <c>string?</c> in case it was absent).
/// </param>
/// <param name="Rssi">Received Signal Strength Indicator in dBm (negative integer; closer to 0 is stronger).</param>
/// <param name="AdvertisementData">
/// Raw payload bytes broadcast by the BLE sensor (nullable <c>byte[]?</c> if empty or unavailable).
/// </param>
public readonly record struct BleAdvertisementProjection(
    int Id,
    DateTime ReceivedAt,
    string? DeviceAddress,
    int Rssi,
    byte[]? AdvertisementData);
