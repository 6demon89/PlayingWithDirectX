// ============================================================================
// File: SensorSummaryInfo.cs
// Purpose: Snapshot model holding the latest known state and readings for a
//          single discovered BLE sensor, displayed in the sensor summary list/cards.
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Immutable summary snapshot for one BLE sensor device.
/// C# syntax note: <c>public readonly record struct</c> creates a compact, immutable value type;
/// parameters with <c>= null</c> or <c>= 0</c> are optional when constructing an instance,
/// and <c>float?</c> / <c>ushort?</c> / <c>double?</c> / <c>string?</c> are nullable types
/// used when a sensor has not reported that particular measurement yet.
/// </summary>
/// <param name="DeviceAddress">Unique Bluetooth MAC/device address of the sensor.</param>
/// <param name="DeviceProfile">Human-readable sensor model or profile name (e.g., STM550B).</param>
/// <param name="LastRssi">Most recent signal strength reading in dBm.</param>
/// <param name="LastSeenAt">Timestamp of the most recent packet received from this sensor.</param>
/// <param name="AuthStatus">Current security authentication status for this sensor.</param>
/// <param name="LatestTemperature">Most recent temperature reading in degrees Celsius, or <c>null</c>.</param>
/// <param name="LatestHumidity">Most recent relative humidity reading in percent, or <c>null</c>.</param>
/// <param name="PacketCount">Total number of packets counted for this sensor in the current batch/session.</param>
/// <param name="LatestIlluminationLux">Most recent light level reading in lux, or <c>null</c>.</param>
/// <param name="LatestVoltageMv">Most recent battery/energy voltage in millivolts (mV), or <c>null</c>.</param>
/// <param name="LatestMagnetState">Most recent magnetic contact state text (e.g., Open/Closed), or <c>null</c>.</param>
public readonly record struct SensorSummaryInfo(
    string DeviceAddress,
    string DeviceProfile,
    int LastRssi,
    DateTime LastSeenAt,
    SensorAuthStatus AuthStatus,
    float? LatestTemperature = null,
    float? LatestHumidity = null,
    int PacketCount = 0,
    ushort? LatestIlluminationLux = null,
    double? LatestVoltageMv = null,
    string? LatestMagnetState = null);
