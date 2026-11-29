// ============================================================================
// File: DataGatheringBLeBackgroundService/BLEObservingService.cs
// Purpose: Uses Windows' built-in Bluetooth Low Energy (BLE) scanner to listen
//          for nearby EnOcean sensor broadcasts (company ID 0x03DA) and save
//          every received advertisement into the database.
// Connections: Registered as a singleton in Program.cs, started by Worker.cs,
//              and writes BleAdvertisement records into DataStorage (DataGathering.DataContext).
// ============================================================================

using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using DataGathering.DataContext;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth.Advertisement;

namespace DataGatheringBLeBackgroundService;

/// <summary>
/// Manages scanning for Bluetooth Low Energy (BLE) manufacturer advertisements
/// from EnOcean devices and persisting them via <see cref="DataStorage"/>.
/// </summary>
public class BLEObservingService
{
    /// <summary>
    /// Database context used to store captured BLE packets.
    /// <c>readonly</c> means this reference can only be assigned in the constructor.
    /// </summary>
    readonly DataStorage dataStorage;

    /// <summary>
    /// Windows BLE watcher that listens for nearby radio broadcasts.
    /// Marked nullable (<c>?</c>) because it is <c>null</c> whenever scanning is stopped.
    /// </summary>
    BluetoothLEAdvertisementWatcher? advertisementWatcher;

    /// <summary>
    /// Initializes a new instance of <see cref="BLEObservingService"/> using dependency injection.
    /// </summary>
    /// <param name="storage">The shared <see cref="DataStorage"/> database instance.</param>
    public BLEObservingService(DataStorage storage)
    {
        // Save the injected DataStorage reference so event callbacks can write to the database.
        dataStorage = storage;
    }

    /// <summary>
    /// Configures the Windows BLE advertisement watcher (filtered to EnOcean company ID 0x03DA)
    /// and begins actively listening for nearby sensor broadcasts.
    /// </summary>
    public void StartScan()
    {
        // Only create and configure a new watcher if one is not already active ("is null" is a safe null check).
        if (advertisementWatcher is null)
        {
            // Create the Windows BLE watcher in Active mode (requests scan responses when supported).
            advertisementWatcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Active
            };
            // Create a manufacturer filter so Windows only delivers packets from EnOcean (Company ID 0x03DA).
            var manufacturerDataFilter = new BluetoothLEManufacturerData();
            manufacturerDataFilter.CompanyId = 0x03DA;
            // Attach the filter to the watcher's advertisement filter criteria.
            advertisementWatcher.AdvertisementFilter.Advertisement.ManufacturerData.Add(manufacturerDataFilter);
            // Subscribe ("+=") our handler method to run whenever a matching BLE packet arrives.
            advertisementWatcher.Received += AdvertisementWatcher_Received;
        }
        // Start listening for BLE advertisements on the local Bluetooth adapter.
        advertisementWatcher.Start();
        Console.WriteLine("BLe Observation started");
    }

    /// <summary>
    /// Event handler invoked by Windows each time a matching BLE advertisement packet is received.
    /// </summary>
    /// <param name="sender">The <see cref="BluetoothLEAdvertisementWatcher"/> that captured the packet.</param>
    /// <param name="args">Details of the received BLE advertisement, including address, RSSI, and payload.</param>
    private void AdvertisementWatcher_Received(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        // Guard clause: verify the packet actually includes at least one manufacturer data section.
        if (args.Advertisement.ManufacturerData.Count > 0)
        {
            // Grab the raw Windows byte buffer and company ID from the first manufacturer data entry.
            var buffer = args.Advertisement.ManufacturerData[0].Data;
            var ManufacturerID = args.Advertisement.ManufacturerData[0].CompanyId;
            // Convert the Windows Runtime IBuffer into a standard .NET byte[] array.
            var Payload = buffer.ToArray();
            // Build a BleAdvertisement entity object to save in the database.
            var data = new BleAdvertisement
            {
                RecievedAt = DateTime.Now,
                DeviceAddress = args.BluetoothAddress.ToString("X"),
                Rssi = args.RawSignalStrengthInDBm,
                AdvertisementData = Payload,
                ManufacturerDataHex = Convert.ToHexString(Payload),
            };
            // Try to insert and commit the record to the database; catch errors so one failure doesn't crash scanning.
            try
            {
                dataStorage.BLEDataSet.Add(data);
                dataStorage.SaveChanges();
            }
            catch (Exception ex)
            {
                // Log the exception (you can use a logging framework or console output)
                Console.WriteLine($"Error saving BLE advertisement data: {ex.Message}");
            }
            // Log the received advertisement data
            Console.WriteLine($"Received advertisement from {data.DeviceAddress} with RSSI {data.Rssi} dBm. Manufacturer ID: {ManufacturerID:X}, Data: {BitConverter.ToString(data.AdvertisementData).Replace("-", "")}");
        }
    }

    /// <summary>
    /// Stops BLE scanning, unsubscribes from the <c>Received</c> event to avoid memory leaks,
    /// and clears the watcher reference.
    /// </summary>
    public void StopScan()
    {
        // Only stop and clean up if a watcher instance currently exists.
        if (advertisementWatcher is not null)
        {
            // Stop the Windows BLE radio listener.
            advertisementWatcher.Stop();
            // Unsubscribe ("-=") our handler so the watcher can be garbage-collected cleanly.
            advertisementWatcher.Received -= AdvertisementWatcher_Received;
            // Reset the field to null so StartScan() knows it can create a fresh watcher later.
            advertisementWatcher = null;
        }
    }
}
