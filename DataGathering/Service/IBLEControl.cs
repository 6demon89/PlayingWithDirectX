// ============================================================================
// File: DataGathering/Service/IBLEControl.cs
// Purpose: Defines the IBLEControl interface (contract), which acts like a
//          universal remote-control plug allowing shared MAUI pages to start
//          or stop BLE scanning and listen for packets without caring whether
//          the app is running on Windows or Android.
// Solution Role: Implemented by Windows BLEControl and Android BleScanner, and
//                consumed by shared MAUI UI/service code.
// C# Keywords: namespace, public, interface, void, event, EventHandler&lt;T&gt;.
// ============================================================================

namespace DataGathering.Service;

/// <summary>
/// Cross-platform contract implemented by platform-specific BLE scanners (e.g., Windows <c>BLEControl</c> and Android <c>BleScanner</c>).
/// </summary>
/// <remarks>
/// Think of <see cref="IBLEControl"/> as a standardized wall outlet: the shared UI plugs into
/// <see cref="StartScan"/>, <see cref="StopScan"/>, and <see cref="AdvertisementReceived"/>, while each
/// operating system provides its own hardware wiring behind the scenes.
/// </remarks>
public interface IBLEControl
{
    /// <summary>
    /// Starts scanning for nearby Bluetooth Low Energy (BLE) advertisement packets.
    /// </summary>
    public void StartScan();

    /// <summary>
    /// Stops an active BLE scan to conserve battery and system resources.
    /// </summary>
    public void StopScan();

    /// <summary>
    /// Event raised whenever a BLE advertisement packet is received from a nearby device.
    /// &quot;EventHandler&lt;T&gt;&quot; is the standard .NET pattern for publishing notifications to subscribers.
    /// </summary>
    public event EventHandler<BleAdvertisementEventArgs> AdvertisementReceived;

}
