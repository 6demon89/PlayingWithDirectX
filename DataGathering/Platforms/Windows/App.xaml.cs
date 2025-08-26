using DataGathering.Service;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel.Background;
using Windows.Devices.Bluetooth.Advertisement;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace DataGathering.WinUI
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : MauiWinUIApplication
    {
        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            this.InitializeComponent();
        }

        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }


    public class BLEControl : IBLEControl
    {
        BluetoothLEAdvertisementWatcher advertisementWatcher;

        public event EventHandler<BleAdvertisementEventArgs> AdvertisementReceived;
        public void StartScan()
        {
            if(advertisementWatcher is null)
            {
                advertisementWatcher = new BluetoothLEAdvertisementWatcher
                {
                    ScanningMode = BluetoothLEScanningMode.Active
                };
                var manufacturerDataFilter = new BluetoothLEManufacturerData();
                manufacturerDataFilter.CompanyId = 0x03DA;
                advertisementWatcher.AdvertisementFilter.Advertisement.ManufacturerData.Add(manufacturerDataFilter);
                advertisementWatcher.Received += AdvertisementWatcher_Received;
            }
            advertisementWatcher.Start();
            // Implementation for starting BLE scan
        }

        private void AdvertisementWatcher_Received(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {

            if (args.Advertisement.ManufacturerData.Count > 0)
            {
                var buffer = args.Advertisement.ManufacturerData[0].Data;
                var ManufacturerID = args.Advertisement.ManufacturerData[0].CompanyId;
                var Payload = buffer.ToArray();

            AdvertisementReceived?.Invoke(this, new BleAdvertisementEventArgs
            {
                DeviceAddress = args.BluetoothAddress.ToString("X"),
                Rssi = args.RawSignalStrengthInDBm,
                AdvertisementData = Payload,
                ManufacturerDataHex = Payload,
                ServiceUuids = new List<Guid>()
            });
            }
        }

        public void StopScan()
        {
            if(advertisementWatcher is not null)
            {
                advertisementWatcher.Stop();
                advertisementWatcher.Received -= AdvertisementWatcher_Received;
                advertisementWatcher = null;
            }
        }
    }


}
