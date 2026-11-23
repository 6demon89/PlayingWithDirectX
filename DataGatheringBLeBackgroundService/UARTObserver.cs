using DataGathering.DataContext;
using UARTLib;

namespace DataGatheringBLeBackgroundService;

public class UARTObserver
{
    private readonly ILogger<UARTObserver> _logger;
    readonly DataStorage _dataStorage;

    private readonly FtdiUartManager _ftdiManager = new FtdiUartManager();
    private readonly DeviceMonitorService monitor = new DeviceMonitorService();
    private readonly Dictionary<string, EnOceanDongleDevice> _connectedDevices = new();

    public UARTObserver(ILogger<UARTObserver> logger,DataStorage storage)
    {
        _logger = logger;
        _dataStorage = storage;

    }

    public void StartScan()
    {
        foreach (var serial in monitor.GetConnectedFtdiSerials())
        {
            var enOceanDevice = _ftdiManager.AddDevice(serial);
            _logger.LogInformation($"FTDI device found: {serial}");
            if (enOceanDevice != null)
            {
                _connectedDevices[serial] = enOceanDevice;
                _dataStorage.AddFTDIDevice
                    (
                    serial,
                    enOceanDevice.AppName,
                    enOceanDevice.AppVersion,
                    enOceanDevice.Frequency,
                    enOceanDevice.EurID
                    ).Wait();
                _dataStorage.SaveChanges();


                _logger.LogInformation($"EnOcean Device found {enOceanDevice.AppName} {enOceanDevice.AppVersion} {enOceanDevice.EurID} {enOceanDevice.AdditionalSerialDeviceInfo}");
                try
                {
                    _ftdiManager.StartDeviceCommunication(serial);
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Could not manage to start observation of {serial} UART device {ex.Message}");
                }
            }
        }
        monitor.OnDeviceConnected += serial =>
        {
            _logger.LogInformation($"FTDI device connected: {serial}");
            var enOceanDevice = _ftdiManager.AddDevice(serial);
            if (enOceanDevice != null)
            {
                _connectedDevices[serial] = enOceanDevice;
                _ftdiManager.StartDeviceCommunication(serial);
            }
        };

        monitor.OnDeviceDisconnected += serial =>
        {
            _logger.LogInformation($"FTDI device disconnected: {serial}");
            _connectedDevices.Remove(serial);
            _ftdiManager.RemoveDevice(serial);
        };

        monitor.Start();
        _ftdiManager.OnDataReceived += async (s, e) =>
        {
            //s = FTDI serial 
            _logger.LogInformation($"Data on {s}: {Convert.ToHexString(e)}");
            //_dataStorage.UartDatas.Add(new() { RawData = e,RecievedAt=DateTime.Now});
            try
            {
            await _dataStorage.AddUartData(e,s,DateTime.Now);
            }
            catch(Exception ex)
            {
                _logger.LogError(ex.Message);
            }
        };
        _ftdiManager.OnTelegramReceived += (s, p) =>
        {
            _logger.LogInformation($"Telegram on {s}: {p}");
        };
    }
}