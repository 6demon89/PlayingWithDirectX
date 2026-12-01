// ============================================================================
// File: DataGathering.Common/TelegramRaw.cs
// Purpose: Defines the TelegramRaw immutable data record, which acts like a sealed
//          shipping envelope holding the raw, undecoded bytes and radio metadata
//          of a single Bluetooth Low Energy (BLE) advertisement packet.
// Solution Role: Shared across DataGathering projects to pass raw sensor
//                telegrams before decoding by STM550BEncoder.
// C# Keywords: namespace, public, record, ulong, short, ushort, byte[].
// ============================================================================

namespace DataGathering.Common;

/// <summary>
/// Represents a raw, undecoded Bluetooth Low Energy (BLE) advertisement packet
/// received from a nearby sensor device.
/// </summary>
/// <remarks>
/// In C#, a <c>record</c> is a lightweight data type whose properties are read-only
/// and automatically compared by their values rather than memory location—similar
/// to an immutable data snapshot or sealed postcard from a sensor.
/// </remarks>
/// <param name="Address">The unique 64-bit hardware address (<c>ulong</c> = unsigned 64-bit integer) of the BLE device.</param>
/// <param name="dBm">The received signal strength in decibel-milliwatts (<c>short</c> = 16-bit signed integer).</param>
/// <param name="Manufacturer">The 16-bit Bluetooth SIG company identifier (<c>ushort</c> = unsigned 16-bit integer), e.g., 0x03DA for EnOcean.</param>
/// <param name="Data">The raw payload bytes (<c>byte[]</c> = array of 8-bit numbers) broadcast by the sensor.</param>
public record TelegramRaw(ulong Address, short dBm, ushort Manufacturer, byte[] Data);
