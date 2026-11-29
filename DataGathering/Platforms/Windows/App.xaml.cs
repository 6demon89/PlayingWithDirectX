// Platforms\Windows\App.xaml.cs: The Windows-specific MAUI application entry point and Windows BLE scanner.
// It hosts the WinUI 3 application and uses Windows.Devices.Bluetooth.Advertisement to listen for EnOcean BLE packets.

// Imports shared IBLEControl interface and BleAdvertisementEventArgs.
using DataGathering.Service;
// Imports WinUI 3 XAML types.
using Microsoft.UI.Xaml;
// Imports .ToArray() extension method for converting Windows Runtime IBuffer objects into byte[] arrays.
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel.Background;
// Imports Windows Bluetooth Low Energy advertisement scanning APIs.
using Windows.Devices.Bluetooth.Advertisement;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

// Uses the DataGathering.WinUI sub-namespace for Windows-specific classes.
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
            // Loads the WinUI XAML definitions generated from Platforms\Windows\App.xaml.
            this.InitializeComponent();
        }

        /// <summary>
        /// Creates the shared cross-platform <see cref="MauiApp"/> configured in <see cref="MauiProgram"/>.
        /// </summary>
        /// <returns>The initialized <see cref="MauiApp"/> instance.</returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }


    /// <summary>
    /// Windows-specific implementation of <see cref="IBLEControl"/> using WinRT's <see cref="BluetoothLEAdvertisementWatcher"/>.
    /// </summary>
    public class BLEControl : IBLEControl
    {
        // Windows BLE watcher object that listens for nearby BLE advertisement broadcasts.
        BluetoothLEAdvertisementWatcher advertisementWatcher;

        /// <summary>
        /// Event raised whenever a matching EnOcean BLE advertisement packet is received on Windows.
        /// </summary>
        public event EventHandler<BleAdvertisementEventArgs> AdvertisementReceived;

        /// <summary>
        /// Configures an active BLE watcher filtered to EnOcean's company ID (0x03DA) and starts scanning.
        /// </summary>
        public void StartScan()
        {
            // Lazily create and configure the watcher the first time StartScan() is called.
            if(advertisementWatcher is null)
            {
                // Active scanning requests scan-response packets in addition to primary advertisements.
                advertisementWatcher = new BluetoothLEAdvertisementWatcher
                {
                    ScanningMode = BluetoothLEScanningMode.Active
                };
                // Filter advertisements so Windows only delivers packets from EnOcean GmbH (Company ID 0x03DA).
                var manufacturerDataFilter = new BluetoothLEManufacturerData();
                manufacturerDataFilter.CompanyId = 0x03DA;
                advertisementWatcher.AdvertisementFilter.Advertisement.ManufacturerData.Add(manufacturerDataFilter);
                // Subscribe our handler method to the watcher's Received event.
                advertisementWatcher.Received += AdvertisementWatcher_Received;
            }
            // Begin listening for matching BLE advertisements.
            advertisementWatcher.Start();
            // Implementation for starting BLE scan
        }

        /// <summary>
        /// Callback invoked by Windows whenever a BLE advertisement matching the filter is received.
        /// </summary>
        /// <param name="sender">The <see cref="BluetoothLEAdvertisementWatcher"/> that raised the event.</param>
        /// <param name="args">Windows event data containing Bluetooth MAC address, RSSI, and manufacturer payload.</param>
        private void AdvertisementWatcher_Received(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {

            // Ensure at least one manufacturer-specific data section is present before reading index 0.
            if (args.Advertisement.ManufacturerData.Count > 0)
            {
                // Extract the raw WinRT IBuffer payload, company ID, and convert the buffer to a C# byte[].
                var buffer = args.Advertisement.ManufacturerData[0].Data;
                var ManufacturerID = args.Advertisement.ManufacturerData[0].CompanyId;
                var Payload = buffer.ToArray();

            // Raise AdvertisementReceived so subscribers (MainPage.AdvHandling) can decode and display the sensor packet.
            // ToString("X") formats the 64-bit numeric Bluetooth address as uppercase hexadecimal.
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

        /// <summary>
        /// Stops the Windows BLE watcher, unsubscribes the event handler, and releases the watcher reference.
        /// </summary>
        public void StopScan()
        {
            if(advertisementWatcher is not null)
            {
                // Stop scanning, detach event handler ("-=") to avoid memory leaks, and reset field to null.
                advertisementWatcher.Stop();
                advertisementWatcher.Received -= AdvertisementWatcher_Received;
                advertisementWatcher = null;
            }
        }
    }


}
