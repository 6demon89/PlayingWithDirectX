// MainActivity.cs: The Android entry Activity and Android-specific Bluetooth Low Energy (BLE) scanner.
// An Android "Activity" represents the single screen hosting the MAUI app and handles runtime Bluetooth permissions.

// Imports Android OS, Bluetooth LE, permission checking, and logging APIs.
using Android;
using Android.App;
using Android.Bluetooth;
using Android.Bluetooth.LE;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Util;
// Imports AndroidX compatibility helpers (ActivityCompat) for requesting permissions across Android versions.
using AndroidX.Core.App;
// Imports IBLEControl and BleAdvertisementEventArgs shared across platforms.
using DataGathering.Service;

namespace DataGathering;

/// <summary>
/// Main Android Activity that launches the MAUI UI and requests Bluetooth runtime permissions on startup.
/// The "[Activity(...)]" attribute registers Android manifest metadata (theme, launcher flag, and config changes that shouldn't recreate the Activity).
/// </summary>
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    /// <summary>
    /// Called by Android when the Activity is first created; sets up the MAUI view and checks Bluetooth permissions.
    /// </summary>
    /// <param name="savedInstanceState">Saved UI state bundle if Android is recreating the Activity, or null on fresh start.</param>
    protected override void OnCreate(Bundle savedInstanceState)
    {
        // Always call the base MauiAppCompatActivity.OnCreate first so MAUI initializes the window and UI host.
        base.OnCreate(savedInstanceState);

        // Android 12+ (API > R / Android 11) introduced separate BLUETOOTH_CONNECT and BLUETOOTH_SCAN runtime permissions.
        if (Build.VERSION.SdkInt > Android.OS.BuildVersionCodes.R && ActivityCompat.CheckSelfPermission(this, Manifest.Permission.BluetoothConnect) != Permission.Granted)
        {
            // Prompt the user for BLUETOOTH_CONNECT permission (request code 102 identifies this request).
            ActivityCompat.RequestPermissions(Microsoft.Maui.ApplicationModel.Platform.CurrentActivity, new string[] { Android.Manifest.Permission.BluetoothConnect }, 102);
        }
        // Prompt for BLUETOOTH_SCAN permission so the app can discover nearby BLE advertisements.
        ActivityCompat.RequestPermissions(Microsoft.Maui.ApplicationModel.Platform.CurrentActivity, new string[] { Android.Manifest.Permission.BluetoothScan }, 102);


        // Android 11 and older (API <= R) use the legacy BLUETOOTH permission instead.
        if (Build.VERSION.SdkInt <= Android.OS.BuildVersionCodes.R && ActivityCompat.CheckSelfPermission(this, Manifest.Permission.Bluetooth) != Permission.Granted)
        {
            ActivityCompat.RequestPermissions(Microsoft.Maui.ApplicationModel.Platform.CurrentActivity, new string[] { Android.Manifest.Permission.Bluetooth }, 102);
        }
    }
}

/// <summary>
/// Android BLE scanner that inherits Android's <see cref="ScanCallback"/> to receive scan results
/// and implements <see cref="IBLEControl"/> so shared MAUI code can start/stop scanning and subscribe to events.
/// </summary>
public class BleScanner : ScanCallback, IBLEControl
{
    // Holds the Android BluetoothLeScanner service instance once StartScan() runs.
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
    /// "?." (null-conditional operator) skips the call safely if scanner is null.
    /// </summary>
    public void StopScan()
    {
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
        Log.Error("BLE", $"Scan failed: {errorCode}");
    }
}