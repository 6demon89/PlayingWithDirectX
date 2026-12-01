// ============================================================================
// File: DataGathering/Platforms/Windows/BLEControl.cs
// Purpose: Defines the Windows-specific BLEControl class, which acts like a
//          tuned radio receiver using Windows.Devices.Bluetooth.Advertisement
//          to capture EnOcean BLE packets (company ID 0x03DA) and forward them
//          through the cross-platform IBLEControl event.
// Solution Role: Implements IBLEControl on Windows inside DataGathering.WinUI
//                so MAUI pages receive BLE advertisements uniformly across
//                Windows and Android.
// C# Keywords: using, namespace, public, class, interface (: IBLEControl),
//              event, var, is null, is not null, +=, -=, ?., private.
// ============================================================================

// Imports shared IBLEControl interface and BleAdvertisementEventArgs.
using DataGathering.Service;
// Imports .ToArray() extension method for converting Windows Runtime IBuffer objects into byte[] arrays.
using System.Runtime.InteropServices.WindowsRuntime;
// Imports Windows Bluetooth Low Energy advertisement scanning APIs.
using Windows.Devices.Bluetooth.Advertisement;

// Uses the DataGathering.WinUI sub-namespace for Windows-specific classes.
namespace DataGathering.WinUI
{
    /// <summary>
    /// Windows-specific implementation of <see cref="IBLEControl"/> using WinRT's <see cref="BluetoothLEAdvertisementWatcher"/>.
    /// </summary>
    /// <remarks>
    /// Think of <see cref="BLEControl"/> as a Windows-only radio scanner tuned strictly to EnOcean's
    /// manufacturer ID (<c>0x03DA</c>), converting Windows Bluetooth events into standard <see cref="BleAdvertisementEventArgs"/>.
    /// </remarks>
    public class BLEControl : IBLEControl
    {
        /// <summary>Windows BLE watcher object that listens for nearby BLE advertisement broadcasts.</summary>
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
            // Only stop and clean up if a watcher has already been created.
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
