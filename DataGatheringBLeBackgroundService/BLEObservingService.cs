using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using DataGathering.DataContext;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth.Advertisement;

namespace DataGatheringBLeBackgroundService;

public class BLEObservingService
{
    readonly DataStorage dataStorage;
    BluetoothLEAdvertisementWatcher? advertisementWatcher;

    public BLEObservingService(DataStorage storage)
    {
        dataStorage = storage;
    }

    public void StartScan()
    {
        if (advertisementWatcher is null)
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
        Console.WriteLine("BLe Observation started");
    }

    private void AdvertisementWatcher_Received(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        if (args.Advertisement.ManufacturerData.Count > 0)
        {
            var buffer = args.Advertisement.ManufacturerData[0].Data;
            var ManufacturerID = args.Advertisement.ManufacturerData[0].CompanyId;
            var Payload = buffer.ToArray();
            var data = new BleAdvertisement
            {
                RecievedAt = DateTime.Now,
                DeviceAddress = args.BluetoothAddress.ToString("X"),
                Rssi = args.RawSignalStrengthInDBm,
                AdvertisementData = Payload,
                ManufacturerDataHex = Convert.ToHexString(Payload),
            };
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

    public void StopScan()
    {
        if (advertisementWatcher is not null)
        {
            advertisementWatcher.Stop();
            advertisementWatcher.Received -= AdvertisementWatcher_Received;
            advertisementWatcher = null;
        }
    }
}
