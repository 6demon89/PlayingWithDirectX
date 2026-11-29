// ============================================================================
// File: ProtocolProfileSwitchingPipeTests.cs
// Purpose: Integration tests verifying runtime protocol-profile switching over
//          the CoreService Named Pipe: starting with the default EnOcean ESP3
//          profile, switching to Dolphin Non-ERP (and sending a 2.4 GHz Command24
//          over the pipe), then switching to Generic AT UART (dropping the
//          EnOcean dongle, connecting the AT modem, and running AT+VER).
// ============================================================================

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

/// <summary>
/// MSTest integration suite testing dynamic JSON protocol profile switching through
/// <see cref="CoreServicePipeClient"/> and <see cref="PipeGatewayService"/>.
/// </summary>
[TestClass]
public class ProtocolProfileSwitchingPipeTests
{
    // Temporary per-test SQLite database path.
    private string _dbPath = string.Empty;

    /// <summary>Creates a fresh temporary SQLite database path before the test runs.</summary>
    [TestInitialize]
    public void Setup()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"dg_proto_test_{Guid.NewGuid():N}.db");
    }

    /// <summary>Clears SQLite pools and removes temporary `.db`, `-wal`, and `-shm` files.</summary>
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

    /// <summary>
    /// Verifies runtime protocol hot-swapping over Named Pipes across three built-in JSON
    /// profiles: <c>enocean-dolphin-esp3</c> -&gt; <c>enocean-dolphin-non-erp</c> -&gt;
    /// <c>generic-at-uart</c>, checking <c>ProtocolChanged</c> notifications, device rescanning,
    /// and profile-specific commands.
    /// </summary>
    [TestMethod]
    public async Task PipeGateway_SupportsRuntimeProtocolSwitching_BetweenEsp3NonErpAndGenericAt()
    {
        // Arrange: Put both an EnOcean USB 515 and an AT Serial Adapter into the fake bus/enumerator.
        string pipeName = $"DataGathering.ProtoPipe.{Guid.NewGuid():N}";
        var bus = new FakeFtdiBus();
        bus.Register(FakeEnOceanProfile.Usb515("FT_ENOCEAN_515"));
        var atFake = new FakeAtFtdiDevice("FT_AT_01", "ACME AT Dongle", "FW 3.1.0");
        bus.Enumerator.Devices.Add(new FtdiDeviceInfo("FT_AT_01", "FTDI AT Serial Adapter", FTDI.FT_DEVICE.FT_DEVICE_232R, 0x04036001, 20, 0));

        // Local factory function returning a router that picks between FakeFtdiBus and FakeAtFtdiDevice by serial.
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

        // Arrange: Boot the full CoreService stack initialized with the default ESP3 protocol profile.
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
            // Arrange: Connect a pipe client and watch `ProtocolChanged` broadcasts using a SemaphoreSlim counter.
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

            // Act & Assert 1: Confirm default profile is active, JSON is included, >=3 profiles exist, and USB 515 connected.
            // 1. Default profile is enocean-dolphin-esp3 and FT_ENOCEAN_515 is connected
            var active = await client.GetActiveProtocolAsync();
            Assert.AreEqual(ProtocolDefinitionLoader.DefaultBuiltInProfileId, active.Id);
            Assert.IsFalse(string.IsNullOrWhiteSpace(active.ProtocolJson));

            var available = await client.ListProtocolsAsync();
            Assert.IsTrue(available.Count >= 3);

            var initialDevices = await client.GetDevicesAsync();
            Assert.AreEqual(1, initialDevices.Count);
            Assert.AreEqual("FT_ENOCEAN_515", initialDevices[0].SerialNumber);

            // Act & Assert 2: Switch to Non-ERP Dolphin JSON profile with RescanDevices=true, then send a Command24.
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

            // Act & Assert 3: Switch to Generic AT UART profile -> EnOcean dongle is dropped and AT modem connects.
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

    /// <summary>
    /// Private <see cref="IFtdiDevice"/> router that delegates <c>FT_AT_01</c> to
    /// <see cref="FakeAtFtdiDevice"/> and all other serial numbers to the EnOcean fake bus.
    /// </summary>
    private sealed class SwitchableRouter : IFtdiDevice
    {
        private readonly IFtdiDevice _busDevice;
        private readonly IFtdiDevice _atDevice;
        private IFtdiDevice? _selected;

        /// <summary>Initializes the router with its EnOcean bus device and AT fake device.</summary>
        public SwitchableRouter(IFtdiDevice busDevice, IFtdiDevice atDevice)
        {
            _busDevice = busDevice;
            _atDevice = atDevice;
        }

        /// <summary>Gets whether the currently selected target device is open.</summary>
        public bool IsOpen => _selected?.IsOpen ?? false;

        /// <summary>Routes open-by-serial to either the AT fake or the EnOcean bus.</summary>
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
