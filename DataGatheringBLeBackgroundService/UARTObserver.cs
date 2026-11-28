using DataGathering.DataContext;
using UARTLib;
using UARTLib.Protocols;

namespace DataGatheringBLeBackgroundService;

public class UARTObserver
{
    private readonly ILogger<UARTObserver> _logger;
    private readonly DataStorage _dataStorage;
    private readonly FtdiUartManager _ftdiManager;
    private readonly DeviceMonitorService _monitor;
    private readonly Dictionary<string, EnOceanDongleDevice> _connectedDevices = new();

    public ProtocolDefinition ActiveProtocol => _ftdiManager.ActiveProtocol;

    public UARTObserver(ILogger<UARTObserver> logger, DataStorage storage, ProtocolDefinition? protocol = null)
    {
        _logger = logger;
        _dataStorage = storage;

        var activeProtocol = protocol ?? ProtocolDefinitionLoader.Default;
        _ftdiManager = new FtdiUartManager(
            () => new FtdiDeviceAdapter(),
            new FtdiDeviceEnumeratorAdapter(),
            new FtdiSnifferOptions(),
            activeProtocol);
        _monitor = new DeviceMonitorService(new FtdiDeviceEnumeratorAdapter(), activeProtocol);
    }

    public void LoadProtocol(ProtocolDefinition protocol)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        _monitor.SetProtocolDefinition(protocol);
        _ftdiManager.LoadProtocolDefinition(protocol);
        _connectedDevices.Clear();
    }

    public void StartScan()
    {
        foreach (var serial in _monitor.GetConnectedFtdiSerials())
        {
            var device = _ftdiManager.AddDevice(serial);
            _logger.LogInformation("FTDI device found: {Serial}", serial);
            if (device != null)
            {
                _connectedDevices[serial] = device;
                _dataStorage.AddFTDIDevice(
                    serial,
                    device.AppName,
                    device.AppVersion,
                    device.Frequency,
                    device.EurID
                    ).Wait();
                _dataStorage.SaveChanges();

                _logger.LogInformation(
                    "Protocol '{ProtocolId}' Device found {AppName} {AppVersion} {EurID} {Info}",
                    device.ProtocolId,
                    device.AppName,
                    device.AppVersion,
                    device.EurID,
                    device.AdditionalSerialDeviceInfo);
                try
                {
                    _ftdiManager.StartDeviceCommunication(serial);
                }
                catch (Exception ex)
                {
                    _logger.LogError("Could not manage to start observation of {Serial} UART device: {Message}", serial, ex.Message);
                }
            }
        }

        _monitor.OnDeviceConnected += serial =>
        {
            _logger.LogInformation("FTDI device connected: {Serial}", serial);
            var device = _ftdiManager.AddDevice(serial);
            if (device != null)
            {
                _connectedDevices[serial] = device;
                _ftdiManager.StartDeviceCommunication(serial);
            }
        };

        _monitor.OnDeviceDisconnected += serial =>
        {
            _logger.LogInformation("FTDI device disconnected: {Serial}", serial);
            _connectedDevices.Remove(serial);
            _ftdiManager.RemoveDevice(serial);
        };

        _monitor.Start();
        _ftdiManager.OnDataReceived += async (s, e) =>
        {
            _logger.LogInformation("Data on {Serial}: {Hex}", s, Convert.ToHexString(e));
            try
            {
                await _dataStorage.AddUartData(e, s, DateTime.Now);
            }
            catch (Exception ex)
            {
                _logger.LogError("{Message}", ex.Message);
            }
        };
        _ftdiManager.OnProtocolPacketReceived += (s, p) =>
        {
            _logger.LogInformation("Packet on {Serial} [{Protocol}]: {Summary}", s, p.ProtocolName, p.Summary);
        };
    }
}