// ============================================================================
// File: DataGathering/Model/TelegramRaw.cs
// Purpose: Defines the TelegramRaw immutable data record in the MAUI app,
//          which acts like a sealed shipping envelope storing the raw bytes
//          and radio metadata of a received BLE telegram.
// Solution Role: Used by DataGathering MAUI UI/model code to hold raw BLE
//                sensor advertisements before decoding with STM550BEncoder.
// C# Keywords: using, namespace, public, record, ulong, short, ushort, byte[].
// ============================================================================

using System;

namespace DataGathering.Model;

/// <summary>
/// Immutable data record holding the raw fields of a received BLE telegram.
/// </summary>
/// <remarks>
/// A <c>record</c> in C# is a concise reference type primarily used to store immutable data values—like
/// a sealed postcard carrying the device address, signal strength, company ID, and raw payload bytes.
/// </remarks>
/// <param name="Address">64-bit Bluetooth device address.</param>
/// <param name="dBm">Received signal strength indicator (RSSI) in decibel-milliwatts.</param>
/// <param name="Manufacturer">16-bit Bluetooth SIG manufacturer/company identifier (e.g., 0x03DA for EnOcean).</param>
/// <param name="Data">Raw manufacturer-specific payload byte array.</param>
public record TelegramRaw(ulong Address, short dBm, ushort Manufacturer, byte[] Data);
