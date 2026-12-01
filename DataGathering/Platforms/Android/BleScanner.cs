// ============================================================================
// File: DataGathering/Platforms/Android/BleScanner.cs
// Purpose: Defines the Android-specific BleScanner class, which acts like a
//          radio antenna adapter listening to Android's BluetoothLeScanner
//          and translating ScanResult packets into BleAdvertisementEventArgs.
// Solution Role: Implements IBLEControl on Android so shared MAUI code can
//                start/stop BLE scanning and receive EnOcean advertisements
//                identically across Windows and Android.
// C# Keywords: using, namespace, public, class, inheritance (: ScanCallback),
//              interface (IBLEControl), event, override, var, ?., byte[]?, List&lt;Guid&gt;.
// ============================================================================

// Imports Android Bluetooth LE scanning, context, and logging APIs.
using Android.Bluetooth;
using Android.Bluetooth.LE;
using Android.Content;
using Android.Util;
// Imports IBLEControl and BleAdvertisementEventArgs shared across platforms.
using DataGathering.Service;

namespace DataGathering;

/// <summary>
/// Android BLE scanner that inherits Android's <see cref="ScanCallback"/> to receive scan results
/// and implements <see cref="IBLEControl"/> so shared MAUI code can start/stop scanning and subscribe to events.
/// </summary>
/// <remarks>
/// Think of <see cref="BleScanner"/> as a translator between Android's native Bluetooth hardware callbacks
/// and the cross-platform <see cref="IBLEControl"/> interface used by the rest of the MAUI app.
/// </remarks>
public class BleScanner : ScanCallback, IBLEControl
{
    /// <summary>Holds the Android <see cref="BluetoothLeScanner"/> service instance once <see cref="StartScan"/> runs.</summary>
    BluetoothLeScanner scanner;

    /// <summary>
    /// Event raised on every BLE advertisement packet discovered by Android's BLE scanner.
    /// </summary>
    public event EventHandler<BleAdvertisementEventArgs> AdvertisementReceived;

    /// <summary>
    /// Obtains Android's Bluetooth system service and begins scanning for nearby BLE advertisements.
    /// </summary>
    public void StartScan()
    {
        // Look up the system BluetoothManager service and get the device's Bluetooth radio Adapter.
        var bluetoothManager = (BluetoothManager)Android.App.Application.Context.GetSystemService(Context.BluetoothService);
        var bluetoothAdapter = bluetoothManager.Adapter;

        // Abort early if the user has Bluetooth turned off.
        if (!bluetoothAdapter.IsEnabled)
        {
            Log.Debug("BLE", "Bluetooth is not enabled.");
            return;
        }

        // Retrieve the BLE scanner helper and pass "this" (ScanCallback) to receive OnScanResult callbacks.
        scanner = bluetoothAdapter.BluetoothLeScanner;
        scanner.StartScan(this);
        Log.Debug("BLE", "Started BLE scan.");
    }

    /// <summary>
    /// Stops an ongoing BLE scan if the scanner has been initialized.
    /// </summary>
    /// <remarks>
    /// <c>?.</c> (null-conditional operator) skips the call safely if <c>scanner</c> is <c>null</c>.
    /// </remarks>
    public void StopScan()
    {
        // Stop scanning only if a scanner reference was previously obtained in StartScan().
        scanner?.StopScan(this);
        Log.Debug("BLE", "Stopped BLE scan.");
    }

    /// <summary>
    /// Android callback invoked whenever a BLE advertisement packet is detected.
    /// </summary>
    /// <param name="callbackType">Indicates how the scan result was triggered (e.g., all matches vs first match).</param>
    /// <param name="result">Contains the remote BluetoothDevice, signal strength (RSSI), and raw ScanRecord.</param>
    public override void OnScanResult(ScanCallbackType callbackType, ScanResult result)
    {
        // Extract raw advertisement bytes, EnOcean manufacturer data (0x03DA), and advertised GATT service UUIDs.
        var advData = result.ScanRecord?.GetBytes();
        var manufacturerDataHex = ParseManufacturerData(result.ScanRecord);
        var serviceUuids = ParseServiceUuids(result.ScanRecord);

        // Notify subscribers (such as MainPage.AdvHandling) if any are attached ("?.").
        AdvertisementReceived?.Invoke(this, new BleAdvertisementEventArgs
        {
            DeviceAddress = result.Device.Address,
            Rssi = result.Rssi,
            AdvertisementData = advData,
            ManufacturerDataHex = manufacturerDataHex,
            ServiceUuids = serviceUuids
        });
    }

    /// <summary>
    /// Extracts EnOcean manufacturer-specific payload bytes (company ID 0x03DA) from an Android <see cref="ScanRecord"/>.
    /// </summary>
    /// <param name="record">The parsed BLE scan record from Android.</param>
    /// <returns>The manufacturer payload byte array, or <c>null</c> if 0x03DA data is missing or empty.</returns>
    private byte[]? ParseManufacturerData(ScanRecord record)
    {
        // 0x03DA is EnOcean GmbH's Bluetooth SIG assigned 16-bit company identifier.
        var manufacturerData = record?.GetManufacturerSpecificData(0x03DA);
        // Return null when the advertisement does not carry any EnOcean manufacturer data.
        if (manufacturerData == null || manufacturerData.Length == 0)
            return null;
        return manufacturerData;
    }

    /// <summary>
    /// Converts Android <c>ParcelUuid</c> service entries from a <see cref="ScanRecord"/> into .NET <see cref="Guid"/> values.
    /// </summary>
    /// <param name="record">The parsed BLE scan record from Android.</param>
    /// <returns>A list of <see cref="Guid"/> values representing advertised BLE services.</returns>
    private List<Guid> ParseServiceUuids(ScanRecord record)
    {
        // Prepare an empty list to collect parsed .NET Guid service identifiers.
        var uuids = new List<Guid>();
        var parcelUuids = record?.ServiceUuids;
        if (parcelUuids != null)
        {
            // Convert each Java ParcelUuid string into a standard C# Guid.
            foreach (var uuid in parcelUuids)
            {
                uuids.Add(Guid.Parse(uuid.ToString()));
            }
        }
        return uuids;
    }

    /// <summary>
    /// Android callback invoked when the BLE scan fails to start or encounters a hardware/system error.
    /// </summary>
    /// <param name="errorCode">Reason code explaining why the BLE scan failed.</param>
    public override void OnScanFailed(ScanFailure errorCode)
    {
        // Write the scan failure reason code to Android's Logcat error stream for diagnostics.
        Log.Error("BLE", $"Scan failed: {errorCode}");
    }
}
