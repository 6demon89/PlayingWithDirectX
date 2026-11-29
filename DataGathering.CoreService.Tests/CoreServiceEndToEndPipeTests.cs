// ============================================================================
// File: CoreServiceEndToEndPipeTests.cs
// Purpose: Full end-to-end integration tests for DataGathering.CoreService over
//          Windows Named Pipes. Wires together FakeFtdiBus, FtdiUartManager,
//          MultiDongleCoordinator, UartDataPersistenceService (temp SQLite DB),
//          AndroidSyncHostedService, LocalBleObserverHostedService,
//          PipeGatewayService, and CoreServicePipeClient (loopback UI clients).
// ============================================================================

using DataGathering.CoreService;
using DataGathering.Pipes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;
using UARTLib.Tests;

namespace DataGathering.CoreService.Tests;

/// <summary>
/// MSTest end-to-end integration suite verifying Named Pipe IPC, multi-dongle radio
/// streaming, bi-directional commands, SQLite persistence, and live BLE pushes.
/// </summary>
[TestClass]
public class CoreServiceEndToEndPipeTests
{
    // Unique temp SQLite database path created per test run.
    private string _dbPath = string.Empty;

    /// <summary>Creates a unique temporary SQLite database path before each test.</summary>
    [TestInitialize]
    public void Setup()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"dg_e2e_test_{Guid.NewGuid():N}.db");
    }

    /// <summary>Clears SQLite connection pools and deletes the temporary database files after each test.</summary>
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

    /// <summary>Fast FTDI probe/poll timings for deterministic in-memory integration runs.</summary>
    private static FtdiSnifferOptions FastSnifferOptions => new()
    {
        ProbeTimeout = TimeSpan.FromMilliseconds(250),
        DefaultCommandTimeout = TimeSpan.FromMilliseconds(600),
        ProbeRetries = 2,
        PollIntervalMs = 1
    };

    /// <summary>
    /// End-to-end test simulating the full DolphinView workflow: 3 simultaneous EnOcean
    /// dongles (USB 300, USB 515, USB 400J) + 1 skipped non-EnOcean device, 2 concurrent
    /// Named Pipe clients (wildcard vs. single-serial filter), bi-directional ESP3 commands,
    /// Android sync status push, batched SQLite history query, and device start/stop/reconnect.
    /// </summary>
    [TestMethod]
    public async Task FullDolphinViewWorkflow_MultiDongle_NamedPipe_BiDirectional_Storage_And_AndroidSync()
    {
        // Arrange: Use a unique GUID-based Named Pipe name so parallel test runs never collide.
        string pipeName = $"DataGathering.TestPipe.{Guid.NewGuid():N}";
        var bus = new FakeFtdiBus();
        var dev300 = bus.Register(FakeEnOceanProfile.Usb300("FT_USB300"));
        var dev515 = bus.Register(FakeEnOceanProfile.Usb515("FT_USB515"));
        var dev400j = bus.Register(FakeEnOceanProfile.Usb400J("FT_USB400J"));
        bus.Register(FakeEnOceanProfile.NonEnOcean("FT_IGNORE"));

        // Arrange: `Options.Create(...)` wraps CoreServiceOptions in IOptions<T> just like ASP.NET/Generic Host DI.
        var options = Options.Create(new CoreServiceOptions
        {
            PipeName = pipeName,
            DatabasePath = _dbPath,
            EnableAndroidSync = false,
            EnableHotPlugMonitoring = false,
            AutoStartDevices = true,
            StorageBatchSize = 10,
            StorageFlushIntervalMs = 25
        });

        // Arrange: Compose the full CoreService object graph with NullLogger (no console/file log noise).
        using var ftdiManager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, FastSnifferOptions);
        using var deviceMonitor = new DeviceMonitorService(bus.Enumerator);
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
        // Act: Start the CoreService worker (starts persistence, discovers/opens dongles, opens Named Pipe server).
        await worker.StartAsync(CancellationToken.None);

        // `try ... finally` guarantees worker.StopAsync runs even if an Assert throws midway through the test.
        try
        {
            // Arrange: Open two independent Named Pipe loopback clients simulating two UI windows.
            // Connect TWO simultaneous NamedPipe clients (simulating WPF main UI + secondary monitor)
            using var wpfClientAll = new CoreServicePipeClient(pipeName, TimeSpan.FromSeconds(3));
            using var wpfClient515Only = new CoreServicePipeClient(pipeName, TimeSpan.FromSeconds(3));

            await wpfClientAll.ConnectAsync(TimeSpan.FromSeconds(3));
            await wpfClient515Only.ConnectAsync(TimeSpan.FromSeconds(3));

            Assert.IsTrue(await wpfClientAll.PingAsync());
            Assert.IsTrue(await wpfClient515Only.PingAsync());

            // Act & Assert 1: Confirm only the 3 EnOcean dongles connected and are streaming.
            // 1. Verify all 3 EnOcean dongles discovered & streaming simultaneously (non-EnOcean skipped)
            var devices = await wpfClientAll.GetDevicesAsync();
            Assert.AreEqual(3, devices.Count);
            Assert.IsTrue(devices.All(d => d.IsConnected && d.IsStreaming));
            Assert.IsTrue(devices.Any(d => d.SerialNumber == "FT_USB300" && d.DeviceFamily == nameof(EnOceanDeviceFamily.Usb300)));
            Assert.IsTrue(devices.Any(d => d.SerialNumber == "FT_USB515" && d.DeviceFamily == nameof(EnOceanDeviceFamily.Usb515)));
            Assert.IsTrue(devices.Any(d => d.SerialNumber == "FT_USB400J" && d.DeviceFamily == nameof(EnOceanDeviceFamily.Usb400J)));

            // Arrange 2: Subscribe client 1 to "*" (all dongles) and client 2 to only "FT_USB515".
            // 2. Subscribe client 1 to ALL dongles ("*"), client 2 to ONLY "FT_USB515"
            var allClientRx = new List<Esp3PacketDto>();
            var allClientTx = new List<Esp3PacketDto>();
            var only515Rx = new List<Esp3PacketDto>();
            var allRxSignal = new ManualResetEventSlim(false);
            var only515Signal = new ManualResetEventSlim(false);
            var syncPushSignal = new ManualResetEventSlim(false);
            AndroidSyncStatusDto? receivedSyncPush = null;

            wpfClientAll.Esp3PacketReceived += p =>
            {
                if (p.PacketType is (byte)Esp3PacketType.RadioErp1 or (byte)Esp3PacketType.RadioErp2)
                {
                    lock (allClientRx)
                    {
                        allClientRx.Add(p);
                        if (allClientRx.Count >= 3) allRxSignal.Set();
                    }
                }
            };
            wpfClientAll.Esp3PacketSent += p => { lock (allClientTx) allClientTx.Add(p); };
            wpfClientAll.AndroidSyncUpdated += s =>
            {
                receivedSyncPush = s;
                syncPushSignal.Set();
            };

            wpfClient515Only.Esp3PacketReceived += p =>
            {
                if (p.PacketType is (byte)Esp3PacketType.RadioErp1 or (byte)Esp3PacketType.RadioErp2)
                {
                    lock (only515Rx)
                    {
                        only515Rx.Add(p);
                        only515Signal.Set();
                    }
                }
            };

            await wpfClientAll.SubscribeAsync(new[] { PipeActions.AllDonglesWildcard }, includeRawBytes: false);
            await wpfClient515Only.SubscribeAsync(new[] { "FT_USB515" }, includeRawBytes: false);

            // Act & Assert 3: Inject 1 radio telegram into each of the 3 fake dongles and verify pipe routing filters.
            // 3. Inject simultaneous radio telegrams on ALL THREE dongles
            dev300.InjectRxPacket(Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x30 }, new byte[] { 0x01, 0x02, 0x03, 0x04 }, 0x30));
            dev515.InjectRxPacket(Esp3Codec.CreateRadioErp2Packet(new byte[] { 0x20, 0x05, 0x11, 0x22, 0x33, 0x10 }));
            dev400j.InjectRxPacket(Esp3Codec.CreateRadioErp2Packet(new byte[] { 0x20, 0x05, 0x44, 0x55, 0x66, 0x20 }));

            Assert.IsTrue(allRxSignal.Wait(TimeSpan.FromSeconds(3)), "WPF wildcard client should receive telegrams from all 3 dongles.");
            Assert.IsTrue(only515Signal.Wait(TimeSpan.FromSeconds(3)), "Filtered WPF client should receive USB515 telegram.");
            // Brief wait to ensure no stray packets for other dongles leak into wpfClient515Only.
            await Task.Delay(50);

            lock (only515Rx)
            {
                Assert.AreEqual(1, only515Rx.Count);
                Assert.AreEqual("FT_USB515", only515Rx[0].SerialNumber);
            }

            // Act & Assert 4: Round-trip CommonCommand, RadioErp1, RadioErp2, and raw ESP3 commands over Named Pipe.
            // 4. Bi-directional ESP3 commands from WPF client -> NamedPipe -> CoreService -> FTDI -> Response -> WPF
            var versionResp = await wpfClientAll.SendCommonCommandAsync(new CommonCommandRequestDto
            {
                SerialNumber = "FT_USB515",
                CommandCode = (byte)EnOceanCommonCommand.CoRdVersion,
                AwaitResponse = true
            });
            Assert.IsNotNull(versionResp);
            Assert.AreEqual((byte)Esp3ReturnCode.Ok, versionResp.ReturnCode);

            var erp1Ack = await wpfClientAll.SendRadioErp1Async(new RadioErp1RequestDto
            {
                SerialNumber = "FT_USB300",
                Rorg = 0xF6,
                PayloadHex = "30",
                SenderIdHex = "FF800001",
                Status = 0x30,
                AwaitResponse = true
            });
            Assert.IsNotNull(erp1Ack);
            Assert.AreEqual((byte)Esp3ReturnCode.Ok, erp1Ack.ReturnCode);

            var erp2Ack = await wpfClientAll.SendRadioErp2Async(new RadioErp2RequestDto
            {
                SerialNumber = "FT_USB400J",
                PayloadHex = "20FFAABB0130",
                AwaitResponse = true
            });
            Assert.IsNotNull(erp2Ack);
            Assert.AreEqual((byte)Esp3ReturnCode.Ok, erp2Ack.ReturnCode);

            var rawEsp3Ack = await wpfClientAll.SendEsp3Async(new SendEsp3RequestDto
            {
                SerialNumber = "FT_USB515",
                RawFrameHex = Convert.ToHexString(EnOceanConstants.GetIdBaseCommand()),
                AwaitResponse = true
            });
            Assert.IsNotNull(rawEsp3Ack);
            Assert.AreEqual((byte)Esp3ReturnCode.Ok, rawEsp3Ack.ReturnCode);

            // Act & Assert 5: Ingest an Android BLE sync payload and confirm live push + GetSyncStatusAsync update.
            // 5. Verify Android sync notification pushes to connected WPF client and updates service status
            await androidSync.ProcessPayloadAsync("""
            [{"id": 5001, "deviceAddress": "E2:15:00:AA:BB:CC", "rssi": -58, "advertisementData": "AABBCCDD"}]
            """);
            Assert.IsTrue(syncPushSignal.Wait(TimeSpan.FromSeconds(2)));
            Assert.IsNotNull(receivedSyncPush);
            Assert.AreEqual(1L, receivedSyncPush.TotalSyncedTelegrams);

            var syncStatus = await wpfClientAll.GetSyncStatusAsync();
            Assert.AreEqual(1L, syncStatus.TotalSyncedTelegrams);

            // Act & Assert 6: Wait briefly for the 25 ms persistence batch timer to flush, then query SQLite via pipe.
            // 6. Verify batched SQLite persistence recorded UART frames and can be queried via NamedPipe
            await Task.Delay(120); // allow 25ms flush batch to commit
            var stored = await wpfClientAll.GetStoredUartDataAsync(new StoredUartQueryDto { SerialNumber = "FT_USB300", Limit = 50 });
            Assert.IsTrue(stored.Count > 0, "Expected persisted UART frames for FT_USB300 in SQLite.");

            // Act & Assert 7: Verify overall service health counters and per-dongle RX/TX byte & packet stats.
            // 7. Verify service status & live per-dongle telemetry counters
            var status = await wpfClientAll.GetStatusAsync();
            Assert.AreEqual(3, status.ConnectedDongleCount);
            Assert.AreEqual(3, status.StreamingDongleCount);
            Assert.AreEqual(2, status.ConnectedPipeClients);
            Assert.IsTrue(status.TotalPersistedUartRecords > 0);

            var updatedDevices = await wpfClientAll.GetDevicesAsync();
            var usb515Stats = updatedDevices.Single(d => d.SerialNumber == "FT_USB515");
            Assert.IsTrue(usb515Stats.RxPacketCount > 0);
            Assert.IsTrue(usb515Stats.TxPacketCount >= 2);
            Assert.IsTrue(usb515Stats.RxByteCount > 0);
            Assert.IsTrue(usb515Stats.TxByteCount > 0);

            // Act & Assert 8: Exercise remote Stop/Start/Disconnect/Connect device control commands over Named Pipe.
            // 8. Verify device control commands (Stop/Start/Disconnect/Connect) over NamedPipe
            await wpfClientAll.StopDeviceAsync("FT_USB300");
            await wpfClientAll.StartDeviceAsync("FT_USB300");
            await wpfClientAll.DisconnectDeviceAsync("FT_USB300");
            Assert.AreEqual(2, (await wpfClientAll.GetDevicesAsync()).Count);

            var reconnected = await wpfClientAll.ConnectDeviceAsync("FT_USB300");
            Assert.AreEqual("FT_USB300", reconnected.SerialNumber);
            Assert.AreEqual(3, (await wpfClientAll.GetDevicesAsync()).Count);

            // Act 9: Unsubscribe the second client cleanly.
            // 9. Verify Unsubscribe works cleanly
            await wpfClient515Only.UnsubscribeAsync();
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Verifies that BLE advertisements from both <see cref="AndroidSyncHostedService"/> (UTC ISO
    /// timestamp converted to local time) and <see cref="LocalBleObserverHostedService"/> persist
    /// to SQLite, push immediately to subscribed Named Pipe clients, and can be queried back
    /// by local timestamp range.
    /// </summary>
    [TestMethod]
    public async Task BleLivePush_AndroidSyncAndLocalBle_PersistToStorage_PushOverPipe_AndQueryByTimestamp()
    {
        // Arrange: Configure CoreService with both AndroidSync and LocalBleObserver wired into PipeGatewayService.
        string pipeName = $"DataGathering.BleLivePipe.{Guid.NewGuid():N}";
        var bus = new FakeFtdiBus();

        var options = Options.Create(new CoreServiceOptions
        {
            PipeName = pipeName,
            DatabasePath = _dbPath,
            EnableAndroidSync = false,
            EnableLocalBleObserver = false,
            EnableHotPlugMonitoring = false,
            AutoStartDevices = false,
            ReconciliationIntervalSeconds = 0
        });

        using var ftdiManager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, FastSnifferOptions);
        using var deviceMonitor = new DeviceMonitorService(bus.Enumerator);
        await using var persistence = new UartDataPersistenceService(options, NullLogger<UartDataPersistenceService>.Instance);
        using var coordinator = new MultiDongleCoordinator(ftdiManager, deviceMonitor, persistence, options, NullLogger<MultiDongleCoordinator>.Instance);
        using var androidSync = new AndroidSyncHostedService(options, NullLogger<AndroidSyncHostedService>.Instance);
        using var localBle = new LocalBleObserverHostedService(options, NullLogger<LocalBleObserverHostedService>.Instance);
        await using var pipeGateway = new PipeGatewayService(
            options,
            coordinator,
            persistence,
            androidSync,
            NullLogger<PipeGatewayService>.Instance,
            NullLoggerFactory.Instance,
            localBle);

        var worker = new CoreServiceWorker(persistence, coordinator, pipeGateway, NullLogger<CoreServiceWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);

        try
        {
            // Arrange: Connect a pipe client and collect live BleAdvertisementDto batches.
            using var wpfClient = new CoreServicePipeClient(pipeName, TimeSpan.FromSeconds(5));
            await wpfClient.ConnectAsync(TimeSpan.FromSeconds(5));
            await wpfClient.SubscribeAsync(new[] { PipeActions.AllDonglesWildcard });

            var pushed = new List<BleAdvertisementDto>();
            var twoBatchesSignal = new ManualResetEventSlim(false);
            wpfClient.BleAdvertisementsReceived += batch =>
            {
                lock (pushed)
                {
                    pushed.AddRange(batch);
                    if (pushed.Count >= 2)
                        twoBatchesSignal.Set();
                }
            };

            DateTime utcSample = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
            DateTime expectedLocal = utcSample.ToLocalTime();

            // Act 1: Ingest an Android sync JSON batch (`$$"""..."""` lets `{{...}}` interpolate C# expressions inside raw JSON).
            // 1. Android sync payload -> persists in SQLite + immediately pushes over NamedPipe with local-normalized timestamp
            var androidResult = await androidSync.ProcessPayloadAsync($$"""
            [{"id": 9001, "deviceAddress": "E2:15:00:AA:00:01", "rssi": -57, "receivedAt": "{{utcSample:O}}", "advertisementData": "01020304AABBCCDD"}]
            """);
            Assert.IsTrue(androidResult.IsValid);
            Assert.AreEqual(1, androidResult.InsertedCount);
            CollectionAssert.AreEqual(new long[] { 9001L }, androidResult.VerifiedIds.ToArray());

            // Act 2: Ingest a simulated local Windows BLE advertisement.
            // 2. Local Windows BLE advertisement -> persists in SQLite with valid hex + immediately pushes over NamedPipe
            DateTime localNow = DateTime.Now;
            var localDto = await localBle.IngestLocalAdvertisementAsync(
                "E2:15:00:BB:00:02",
                -64,
                new byte[] { 0x10, 0x20, 0x30, 0x40, 0xDE, 0xAD, 0xBE, 0xEF },
                localNow);
            Assert.IsNotNull(localDto);
            Assert.AreEqual("10203040DEADBEEF", localDto.ManufacturerDataHex);

            // Assert: Both live BLE notifications arrive over the Named Pipe with correct source, hex, and local timestamps.
            Assert.IsTrue(twoBatchesSignal.Wait(TimeSpan.FromSeconds(3)), "Expected both AndroidSync and LocalBle packets to push live over NamedPipe.");

            lock (pushed)
            {
                var androidPush = pushed.Single(p => p.Source == "AndroidSync");
                Assert.IsTrue(androidPush.Id > 0);
                Assert.AreEqual("E2:15:00:AA:00:01", androidPush.DeviceAddress);
                Assert.AreEqual("01020304AABBCCDD", androidPush.AdvertisementDataHex);
                Assert.AreEqual(expectedLocal, androidPush.ReceivedAt);

                var localPush = pushed.Single(p => p.Source == "LocalBle");
                Assert.AreEqual("E2:15:00:BB:00:02", localPush.DeviceAddress);
                Assert.AreEqual(-64, localPush.Rssi);
                Assert.AreEqual("10203040DEADBEEF", localPush.ManufacturerDataHex);
            }

            // Act & Assert 3: Query stored BLE records over Named Pipe using a local DateTime window covering both samples.
            // 3. WPF can also query stored BLE data from storage filtered by timestamp range
            DateTime minTs = expectedLocal < localNow ? expectedLocal.AddSeconds(-1) : localNow.AddSeconds(-1);
            DateTime maxTs = (expectedLocal > localNow ? expectedLocal : localNow).AddSeconds(2);
            var stored = await wpfClient.GetStoredBleDataAsync(new StoredBleQueryDto
            {
                FromLocal = minTs,
                ToLocal = maxTs,
                Limit = 100
            });
            Assert.AreEqual(2, stored.Count);
            Assert.IsTrue(stored.Any(s => s.DeviceAddress == "E2:15:00:AA:00:01" && s.AdvertisementDataHex == "01020304AABBCCDD"));
            Assert.IsTrue(stored.Any(s => s.DeviceAddress == "E2:15:00:BB:00:02" && s.ManufacturerDataHex == "10203040DEADBEEF"));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }
}

