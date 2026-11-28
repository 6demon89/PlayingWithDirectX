using DataGathering.CoreService;
using DataGathering.Pipes;
using FTD2XX_NET;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;
using UARTLib.Protocols;
using UARTLib.Tests;

namespace DataGathering.CoreService.Tests;

[TestClass]
public class ProtocolProfileSwitchingPipeTests
{
    private string _dbPath = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"dg_proto_test_{Guid.NewGuid():N}.db");
    }

    [TestCleanup]
    public void Cleanup()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var file = _dbPath + suffix;
            if (File.Exists(file))
            {
                try { File.Delete(file); } catch { }
            }
        }
    }

    [TestMethod]
    public async Task PipeGateway_SupportsRuntimeProtocolSwitching_BetweenEsp3NonErpAndGenericAt()
    {
        string pipeName = $"DataGathering.ProtoPipe.{Guid.NewGuid():N}";
        var bus = new FakeFtdiBus();
        bus.Register(FakeEnOceanProfile.Usb515("FT_ENOCEAN_515"));
        var atFake = new FakeAtFtdiDevice("FT_AT_01", "ACME AT Dongle", "FW 3.1.0");
        bus.Enumerator.Devices.Add(new FtdiDeviceInfo("FT_AT_01", "FTDI AT Serial Adapter", FTDI.FT_DEVICE.FT_DEVICE_232R, 0x04036001, 20, 0));

        IFtdiDevice CreateHybridRouter() => new SwitchableRouter(bus.CreateRouter(), atFake);

        var snifferOptions = new FtdiSnifferOptions
        {
            ProbeTimeout = TimeSpan.FromMilliseconds(250),
            DefaultCommandTimeout = TimeSpan.FromMilliseconds(500),
            ProbeRetries = 2,
            PollIntervalMs = 1
        };

        var options = Options.Create(new CoreServiceOptions
        {
            PipeName = pipeName,
            DatabasePath = _dbPath,
            EnableAndroidSync = false,
            EnableHotPlugMonitoring = false,
            AutoStartDevices = true,
            ReconciliationIntervalSeconds = 0
        });

        using var ftdiManager = new FtdiUartManager(CreateHybridRouter, bus.Enumerator, snifferOptions, ProtocolDefinitionLoader.Default);
        using var deviceMonitor = new DeviceMonitorService(bus.Enumerator, ProtocolDefinitionLoader.Default);
        await using var persistence = new UartDataPersistenceService(options, NullLogger<UartDataPersistenceService>.Instance);
        using var coordinator = new MultiDongleCoordinator(ftdiManager, deviceMonitor, persistence, options, NullLogger<MultiDongleCoordinator>.Instance);
        using var androidSync = new AndroidSyncHostedService(options, NullLogger<AndroidSyncHostedService>.Instance);
        await using var pipeGateway = new PipeGatewayService(
            options,
            coordinator,
            persistence,
            androidSync,
            NullLogger<PipeGatewayService>.Instance,
            NullLoggerFactory.Instance);

        var worker = new CoreServiceWorker(persistence, coordinator, pipeGateway, NullLogger<CoreServiceWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);

        try
        {
            using var client = new CoreServicePipeClient(pipeName, TimeSpan.FromSeconds(5));
            await client.ConnectAsync(TimeSpan.FromSeconds(5));
            await client.SubscribeAsync(new[] { PipeActions.AllDonglesWildcard });

            var protocolEvents = new List<ProtocolProfileInfoDto>();
            var protoSignal = new SemaphoreSlim(0);
            client.ProtocolChanged += info =>
            {
                lock (protocolEvents) protocolEvents.Add(info);
                protoSignal.Release();
            };

            // 1. Default profile is enocean-dolphin-esp3 and FT_ENOCEAN_515 is connected
            var active = await client.GetActiveProtocolAsync();
            Assert.AreEqual(ProtocolDefinitionLoader.DefaultBuiltInProfileId, active.Id);
            Assert.IsFalse(string.IsNullOrWhiteSpace(active.ProtocolJson));

            var available = await client.ListProtocolsAsync();
            Assert.IsTrue(available.Count >= 3);

            var initialDevices = await client.GetDevicesAsync();
            Assert.AreEqual(1, initialDevices.Count);
            Assert.AreEqual("FT_ENOCEAN_515", initialDevices[0].SerialNumber);

            // 2. Dynamically load enocean-dolphin-non-erp.protocol.json
            var nonErpInfo = await client.LoadProtocolAsync(new LoadProtocolRequestDto
            {
                FilePath = ProtocolDefinitionLoader.NonErpBuiltInProfileId,
                RescanDevices = true
            });
            Assert.AreEqual(ProtocolDefinitionLoader.NonErpBuiltInProfileId, nonErpInfo.Id);
            Assert.IsTrue(await protoSignal.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.AreEqual(ProtocolDefinitionLoader.NonErpBuiltInProfileId, deviceMonitor.ActiveProtocol.Id);

            var nonErpDevices = await client.GetDevicesAsync();
            Assert.AreEqual(1, nonErpDevices.Count);
            Assert.AreEqual("FT_ENOCEAN_515", nonErpDevices[0].SerialNumber);
            Assert.AreEqual(ProtocolDefinitionLoader.NonErpBuiltInProfileId, nonErpDevices[0].ProtocolId);

            // Send a Non-ERP 2.4 GHz command defined in the JSON profile
            var cmdResp = await client.SendProtocolCommandAsync(new ProtocolCommandRequestDto
            {
                SerialNumber = "FT_ENOCEAN_515",
                CommandId = "command24_set_channel",
                ParametersHex = "0F",
                AwaitResponse = true
            });
            Assert.IsNotNull(cmdResp);
            Assert.AreEqual((byte)Esp3ReturnCode.Ok, cmdResp.ReturnCode);

            // 3. Dynamically load generic-at-uart.protocol.json -> drops EnOcean device, connects AT dongle!
            var atInfo = await client.LoadProtocolAsync(new LoadProtocolRequestDto
            {
                FilePath = ProtocolDefinitionLoader.GenericAtBuiltInProfileId,
                RescanDevices = true
            });
            Assert.AreEqual(ProtocolDefinitionLoader.GenericAtBuiltInProfileId, atInfo.Id);
            Assert.IsTrue(await protoSignal.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.AreEqual(ProtocolDefinitionLoader.GenericAtBuiltInProfileId, deviceMonitor.ActiveProtocol.Id);

            var atDevices = await client.GetDevicesAsync();
            Assert.AreEqual(1, atDevices.Count);
            Assert.AreEqual("FT_AT_01", atDevices[0].SerialNumber);
            Assert.AreEqual("ACME AT Dongle", atDevices[0].AppDescription);

            var atVerResp = await client.SendProtocolCommandAsync(new ProtocolCommandRequestDto
            {
                SerialNumber = "FT_AT_01",
                CommandId = "at_version",
                AwaitResponse = true
            });
            Assert.IsNotNull(atVerResp);
            Assert.AreEqual("FW 3.1.0", atVerResp.Summary);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private sealed class SwitchableRouter : IFtdiDevice
    {
        private readonly IFtdiDevice _busDevice;
        private readonly IFtdiDevice _atDevice;
        private IFtdiDevice? _selected;

        public SwitchableRouter(IFtdiDevice busDevice, IFtdiDevice atDevice)
        {
            _busDevice = busDevice;
            _atDevice = atDevice;
        }

        public bool IsOpen => _selected?.IsOpen ?? false;

        public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber)
        {
            if (string.Equals(serialNumber, "FT_AT_01", StringComparison.OrdinalIgnoreCase))
            {
                _selected = _atDevice;
                return _atDevice.OpenBySerialNumber(serialNumber);
            }
            _selected = _busDevice;
            return _busDevice.OpenBySerialNumber(serialNumber);
        }

        public FTDI.FT_STATUS OpenByIndex(uint index) => _busDevice.OpenByIndex(index);
        public FTDI.FT_STATUS OpenByLocation(uint location) => _busDevice.OpenByLocation(location);
        public FTDI.FT_STATUS Close() => _selected?.Close() ?? FTDI.FT_STATUS.FT_OK;
        public FTDI.FT_STATUS ResetDevice() => _selected?.ResetDevice() ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS Purge(uint mask) => _selected?.Purge(mask) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetBaudRate(uint baudRate) => _selected?.SetBaudRate(baudRate) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity) => _selected?.SetDataCharacteristics(dataBits, stopBits, parity) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff) => _selected?.SetFlowControl(flowControl, xon, xoff) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout) => _selected?.SetTimeouts(readTimeout, writeTimeout) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetLatency(byte latency) => _selected?.SetLatency(latency) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS GetSerialNumber(out string serialNumber) { serialNumber = string.Empty; return _selected?.GetSerialNumber(out serialNumber) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED; }
        public FTDI.FT_STATUS GetDescription(out string description) { description = string.Empty; return _selected?.GetDescription(out description) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED; }
        public FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType) => _selected?.GetDeviceType(ref deviceType) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue) => _selected?.GetRxBytesAvailable(ref rxQueue) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue) => _selected?.GetTxBytesWaiting(ref txQueue) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead) => _selected?.Read(dataBuffer, numBytesToRead, ref numBytesRead) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten) => _selected?.Write(dataBuffer, numBytesToWrite, ref numBytesWritten) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public void Dispose() => _selected?.Dispose();
    }
}
