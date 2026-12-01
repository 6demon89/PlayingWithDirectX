// =============================================================================
// File: IBleTelegramDecoder.cs
// Layer: WPF Services (Binary Telemetry Decoding Contract)
// Purpose:
//   Defines the contract for translating raw BLE advertisement byte payloads
//   into decoded sensor readings, chart points, summary cards, and log entries.
// =============================================================================

using DataGathering.WPF.Models;

namespace DataGathering.WPF.Services;

/// <summary>
/// Contract for decoding a batch of raw Bluetooth Low Energy (BLE) advertisement records into structured telemetry.
/// </summary>
/// <remarks>
/// Separating decoding behind an <c>interface</c> decouples the UI ViewModels from low-level binary bit-twiddling
/// (such as the EnOcean STM 550B 0x03DA format) and makes unit testing straightforward.
/// </remarks>
public interface IBleTelegramDecoder
{
    /// <summary>
    /// Decodes a read-only collection of raw BLE advertisement projections into chart series, statistics,
    /// per-sensor summaries, and human-readable log entries.
    /// </summary>
    /// <param name="advertisements">
    /// The input sequence of raw BLE advertisements to parse. <see cref="IReadOnlyList{T}"/> guarantees the decoder
    /// can inspect elements by index without mutating the caller's collection.
    /// </param>
    /// <returns>
    /// A <see cref="DecodedSensorBatch"/> bundling all extracted temperature, humidity, illumination, voltage,
    /// RSSI, and log data.
    /// </returns>
    DecodedSensorBatch Decode(IReadOnlyList<BleAdvertisementProjection> advertisements);
}

