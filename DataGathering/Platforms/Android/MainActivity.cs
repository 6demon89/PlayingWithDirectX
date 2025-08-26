using Android;
using Android.App;
using Android.Bluetooth;
using Android.Bluetooth.LE;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Util;
using AndroidX.Core.App;
using DataGathering.Service;

namespace DataGathering;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        if (Build.VERSION.SdkInt > Android.OS.BuildVersionCodes.R && ActivityCompat.CheckSelfPermission(this, Manifest.Permission.BluetoothConnect) != Permission.Granted)
        {
            ActivityCompat.RequestPermissions(Microsoft.Maui.ApplicationModel.Platform.CurrentActivity, new string[] { Android.Manifest.Permission.BluetoothConnect }, 102);
        }
        ActivityCompat.RequestPermissions(Microsoft.Maui.ApplicationModel.Platform.CurrentActivity, new string[] { Android.Manifest.Permission.BluetoothScan }, 102);


        if (Build.VERSION.SdkInt <= Android.OS.BuildVersionCodes.R && ActivityCompat.CheckSelfPermission(this, Manifest.Permission.Bluetooth) != Permission.Granted)
        {
            ActivityCompat.RequestPermissions(Microsoft.Maui.ApplicationModel.Platform.CurrentActivity, new string[] { Android.Manifest.Permission.Bluetooth }, 102);
        }
    }
}

public class BleScanner : ScanCallback, IBLEControl
{
    BluetoothLeScanner scanner;

    public event EventHandler<BleAdvertisementEventArgs> AdvertisementReceived;

    public void StartScan()
    {
        var bluetoothManager = (BluetoothManager)Android.App.Application.Context.GetSystemService(Context.BluetoothService);
        var bluetoothAdapter = bluetoothManager.Adapter;

        if (!bluetoothAdapter.IsEnabled)
        {
            Log.Debug("BLE", "Bluetooth is not enabled.");
            return;
        }

        scanner = bluetoothAdapter.BluetoothLeScanner;
        scanner.StartScan(this);
        Log.Debug("BLE", "Started BLE scan.");
    }

    public void StopScan()
    {
        scanner?.StopScan(this);
        Log.Debug("BLE", "Stopped BLE scan.");
    }

    public override void OnScanResult(ScanCallbackType callbackType, ScanResult result)
    {
        var advData = result.ScanRecord?.GetBytes();
        var manufacturerDataHex = ParseManufacturerData(result.ScanRecord);
        var serviceUuids = ParseServiceUuids(result.ScanRecord);

        AdvertisementReceived?.Invoke(this, new BleAdvertisementEventArgs
        {
            DeviceAddress = result.Device.Address,
            Rssi = result.Rssi,
            AdvertisementData = advData,
            ManufacturerDataHex = manufacturerDataHex,
            ServiceUuids = serviceUuids
        });
    }

    private byte[]? ParseManufacturerData(ScanRecord record)
    {
        var manufacturerData = record?.GetManufacturerSpecificData(0x03DA);
        if (manufacturerData == null || manufacturerData.Length == 0)
            return null;
        return manufacturerData;
    }

    private List<Guid> ParseServiceUuids(ScanRecord record)
    {
        var uuids = new List<Guid>();
        var parcelUuids = record?.ServiceUuids;
        if (parcelUuids != null)
        {
            foreach (var uuid in parcelUuids)
            {
                uuids.Add(Guid.Parse(uuid.ToString()));
            }
        }
        return uuids;
    }

    public override void OnScanFailed(ScanFailure errorCode)
    {
        Log.Error("BLE", $"Scan failed: {errorCode}");
    }
}