// ============================================================================
// File: MultiDongleAndAndroidResilienceTests.cs
// Purpose: Stress and fault-recovery integration tests for CoreService:
//          1) 9 simultaneous EnOcean FTDI dongles + 3 concurrent Android BLE
//             devices + concurrent SQLite reader polling with zero data loss
//          2) Abrupt USB unplug (FT_IO_ERROR) on 3 of 9 dongles followed by
//             delayed Windows FTDI driver readiness and hot-plug retry recovery
//          3) Unexpected PipeGatewayService restart and seamless reconnect of
//             an existing CoreServicePipeClient across all 9 dongles
// ============================================================================

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DataGathering.CoreService;
using DataGathering.DataContext;
using DataGathering.Pipes;
using FTD2XX_NET;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;
using UARTLib.Tests;

namespace DataGathering.CoreService.Tests;

/// <summary>
/// MSTest resilience and concurrency suite scaling up to 9 simulated FTDI dongles,
/// 3 parallel Android sync streams, abrupt USB disconnects, and Named Pipe restarts.
/// </summary>
[TestClass]
public sealed class MultiDongleAndAndroidResilienceTests
{
    /// <summary>Generates a unique temporary SQLite database file path for a stress test.</summary>
    private static string CreateTempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"dg_stress_{Guid.NewGuid():N}.db");

    /// <summary>
    /// Builds an array of 9 distinct EnOcean hardware profiles (USB 300/300U/300C/300DB/310,
    /// USB 400J/500U/515, and EOP 350) using C# collection expression syntax (<c>[ ... ]</c>).
    /// </summary>
    private static FakeEnOceanProfile[] CreateNineDongleProfiles() =>
    [
        FakeEnOceanProfile.Usb300("FTDONGLE01"),
        FakeEnOceanProfile.Usb300U("FTDONGLE02"),
        FakeEnOceanProfile.Usb300C("FTDONGLE03"),
        FakeEnOceanProfile.Usb300Db("FTDONGLE04"),
        FakeEnOceanProfile.Usb310("FTDONGLE05"),
        FakeEnOceanProfile.Usb400J("FTDONGLE06"),
        FakeEnOceanProfile.Usb500U("FTDONGLE07"),
        FakeEnOceanProfile.Usb515("FTDONGLE08"),
        FakeEnOceanProfile.Eop350("FTDONGLE09")
    ];

    /// <summary>
    /// Generates a JSON array string simulating one batch of BLE advertisements uploaded by
    /// an Android companion phone.
    /// </summary>
    /// <param name="androidDeviceIdx">1-based index identifying the simulated Android device.</param>
    /// <param name="batchIdx">Batch sequence number.</param>
    /// <param name="itemsPerBatch">Number of BLE records in the JSON array.</param>
    /// <param name="idBase">Starting Android-side primary key ID for this batch.</param>
    private static string BuildAndroidSyncPayload(int androidDeviceIdx, int batchIdx, int itemsPerBatch, int idBase)
    {
        var items = new List<object>(itemsPerBatch);
        DateTime baseUtc = DateTime.UtcNow.AddSeconds(-itemsPerBatch);
        for (int i = 0; i < itemsPerBatch; i++)
        {
            int id = idBase + i;
            // Anonymous object `new { id, ... }` serializes cleanly to JSON with matching property names.
            items.Add(new
            {
                id,
                receivedAt = baseUtc.AddMilliseconds(i * 100).ToString("O"),
                deviceAddress = $"AA:BB:CC:0{androidDeviceIdx}:00:{(i % 16):X2}",
                rssi = -55 - (i % 25),
                advertisementData = "DA030102030405060708090A"
            });
        }
        return JsonSerializer.Serialize(items);
    }

    /// <summary>
    /// Stress-tests 9 dongles sending 360 ESP3 telegrams concurrently with 3 Android clients
    /// pushing 1,500 BLE records (plus duplicate batch retries) while a reader polls SQLite,
    /// verifying zero dropped pipe packets and zero <c>SQLITE_BUSY</c> failures.
    /// </summary>
    [TestMethod]
    public async Task NineDonglesAndThreeAndroidDevices_ConcurrentStreaming_ZeroDataLoss()
    {
        // Arrange: Register all 9 EnOcean dongle families on the fake FTDI bus.
        string dbPath = CreateTempDbPath();
        string pipeName = $"DG_Stress9x3_{Guid.NewGuid():N}";
        var bus = new FakeFtdiBus();
        var profiles = CreateNineDongleProfiles();
        var dongles = profiles.Select(bus.Register).ToArray();

        // Arrange: Large channel capacity (20_000, `_` is a readable digit separator) for burst ingestion.
        var options = Options.Create(new CoreServiceOptions
        {
            PipeName = pipeName,
            DatabasePath = dbPath,
            AutoStartDevices = true,
            EnableHotPlugMonitoring = false,
            EnableAndroidSync = false,
            ReconciliationIntervalSeconds = 0,
            StorageBatchSize = 50,
            StorageFlushIntervalMs = 25,
            StorageChannelCapacity = 20_000
        });

        using var ftdiManager = new FtdiUartManager(
            bus.CreateRouter,
            bus.Enumerator,
            new FtdiSnifferOptions { PollIntervalMs = 1 });
        using var deviceMonitor = new DeviceMonitorService(bus.Enumerator);
        await using var persistence = new UartDataPersistenceService(options, NullLogger<UartDataPersistenceService>.Instance);
        using var coordinator = new MultiDongleCoordinator(ftdiManager, deviceMonitor, persistence, options, NullLogger<MultiDongleCoordinator>.Instance);
        using var androidSync = new AndroidSyncHostedService(options, NullLogger<AndroidSyncHostedService>.Instance);
        await using var gateway = new PipeGatewayService(
            options, coordinator, persistence, androidSync,
            NullLogger<PipeGatewayService>.Instance, NullLoggerFactory.Instance);

        persistence.Start();
        gateway.Start();
        await coordinator.StartAsync();

        Assert.AreEqual(9, coordinator.ConnectedDongleCount, "All 9 EnOcean FTDI dongles must connect.");

        // Arrange: Connect pipe client, subscribe to all dongles, and track per-serial packet counts thread-safely.
        using var client = new CoreServicePipeClient(pipeName, TimeSpan.FromSeconds(10));
        var receivedByDongle = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int totalPipePackets = 0;
        var allPacketsDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        const int packetsPerDongle = 40;
        const int expectedTotalUartPackets = 9 * packetsPerDongle; // 360

        client.Esp3PacketReceived += pkt =>
        {
            receivedByDongle.AddOrUpdate(pkt.SerialNumber, 1, (_, c) => c + 1);
            if (Interlocked.Increment(ref totalPipePackets) >= expectedTotalUartPackets)
                allPacketsDone.TrySetResult(true);
        };

        await client.ConnectAsync(TimeSpan.FromSeconds(5));
        await client.SubscribeAsync(new[] { PipeActions.AllDonglesWildcard });
        var listed = await client.GetDevicesAsync();
        Assert.AreEqual(9, listed.Count, "Pipe client must see all 9 connected dongles.");

        var sw = Stopwatch.StartNew();

        // Act 1: Spawn 9 parallel background tasks (`Task.Run`) injecting 40 ERP1 packets each (360 total).
        // 1. Blast 9 dongles concurrently (360 ESP3 radio telegrams)
        var dongleTasks = Enumerable.Range(0, 9).Select(d => Task.Run(() =>
        {
            var dev = dongles[d];
            for (int i = 0; i < packetsPerDongle; i++)
            {
                var pkt = Esp3Codec.CreateRadioErp1Packet(
                    rorg: 0xF6,
                    payload: new byte[] { (byte)(0x10 + (i % 4)) },
                    senderId: new byte[] { 0x01, 0x02, (byte)(d + 1), (byte)i },
                    status: 0x30);
                dev.InjectRxPacket(pkt);
            }
        })).ToArray();

        // Act 2: Spawn 3 parallel tasks simulating 3 Android phones syncing 10 batches x 50 items,
        // re-sending batch 0 to verify deduplication under heavy concurrent write load.
        // 2. Blast 3 Android devices concurrently (3 x 10 batches x 50 BLE ads = 1,500 records + 1 duplicate batch each!)
        const int batchesPerAndroid = 10;
        const int itemsPerBatch = 50;
        const int expectedBleRows = 3 * batchesPerAndroid * itemsPerBatch; // 1,500
        var androidTasks = Enumerable.Range(1, 3).Select(androidIdx => Task.Run(async () =>
        {
            for (int b = 0; b < batchesPerAndroid; b++)
            {
                int idBase = androidIdx * 100_000 + b * itemsPerBatch + 1;
                string json = BuildAndroidSyncPayload(androidIdx, b, itemsPerBatch, idBase);
                var result = await androidSync.ProcessPayloadAsync(json);
                Assert.IsTrue(result.IsValid, $"Android #{androidIdx} batch {b} failed: {result.Error}");
                Assert.AreEqual(itemsPerBatch, result.VerifiedIds.Count);

                // Re-send batch 0 to verify idempotent duplicate handling under load
                if (b == 0)
                {
                    var dup = await androidSync.ProcessPayloadAsync(json);
                    Assert.IsTrue(dup.IsValid);
                    Assert.AreEqual(0, dup.InsertedCount, "Duplicate Android sync batch must not re-insert rows.");
                    Assert.AreEqual(itemsPerBatch, dup.VerifiedIds.Count);
                }
            }
        })).ToArray();

        // Act 3: Poll SQLite BLEDataSet every 15 ms in parallel to verify WAL mode avoids reader/writer lock errors.
        // 3. Simulate concurrent WPF SQLite reader polling BLEDataSet while writes hammer SQLite
        using var pollCts = new CancellationTokenSource();
        int readChecks = 0;
        var readerTask = Task.Run(async () =>
        {
            while (!pollCts.IsCancellationRequested)
            {
                using var readDb = new DataStorage(dbPath);
                _ = await readDb.BLEDataSet.CountAsync(pollCts.Token);
                Interlocked.Increment(ref readChecks);
                await Task.Delay(15, pollCts.Token);
            }
        });

        // Assert: Wait for all producers and confirm all 360 UART packets arrived over the Named Pipe within 10s.
        await Task.WhenAll(dongleTasks.Concat(androidTasks));
        var completed = await Task.WhenAny(allPacketsDone.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.AreSame(allPacketsDone.Task, completed, $"Expected {expectedTotalUartPackets} pipe packets across 9 dongles, got {totalPipePackets}.");

        // Act: Stop the polling reader, stop coordinator, and flush all queued UART writes to SQLite.
        // Flush UART persistence cleanly and stop concurrent reader
        pollCts.Cancel();
        try { await readerTask; } catch (OperationCanceledException) { }
        coordinator.Stop();
        await persistence.FlushAndStopAsync(CancellationToken.None);
        sw.Stop();

        // Assert: Every single dongle delivered exactly 40 packets and all 1,500 BLE rows + 9 FTDI rows persisted.
        Assert.AreEqual(9, receivedByDongle.Count, "Every one of the 9 dongles must deliver packets over NamedPipe.");
        foreach (var profile in profiles)
            Assert.AreEqual(packetsPerDongle, receivedByDongle[profile.SerialNumber], $"Dongle {profile.SerialNumber} missed pipe packets.");

        using (var verifyDb = new DataStorage(dbPath))
        {
            int persistedFtdi = await verifyDb.FTDIDevices.CountAsync();
            int persistedBle = await verifyDb.BLEDataSet.CountAsync();
            int persistedUart = await verifyDb.UartDatas.CountAsync();

            Assert.AreEqual(9, persistedFtdi, "All 9 FTDI dongles must be registered in SQLite.");
            Assert.AreEqual(expectedBleRows, persistedBle, "All 1,500 BLE records from 3 Android devices must persist with zero SQLITE_BUSY drops.");
            Assert.IsTrue(persistedUart >= 9, $"Expected UART records persisted from all 9 dongles, got {persistedUart}.");
            Console.WriteLine($"[9-Dongle + 3-Android Stress] Elapsed={sw.ElapsedMilliseconds}ms, PipePkts={totalPipePackets}, BleRows={persistedBle}, UartRows={persistedUart}, ConcurrentReads={readChecks}");
        }

        TryDeleteDb(dbPath);
    }

    /// <summary>
    /// Verifies resilience when 3 out of 9 dongles abruptly unplug via <c>FT_IO_ERROR</c>
    /// (without WMI removal events), then re-arrive via hot-plug while the FTDI driver is
    /// temporarily not ready for 120 ms, forcing retry/backoff recovery back to 9 dongles.
    /// </summary>
    [TestMethod]
    public async Task NineDongles_AbruptUsbUnplug_AndDelayedHotPlugReconnect_RecoversToNine()
    {
        // Arrange: Start all 9 dongles with retry backoff enabled (6 retries, 60 ms base delay).
        string dbPath = CreateTempDbPath();
        string pipeName = $"DG_Unplug9_{Guid.NewGuid():N}";
        var bus = new FakeFtdiBus();
        var profiles = CreateNineDongleProfiles();
        var dongles = profiles.Select(bus.Register).ToArray();

        var options = Options.Create(new CoreServiceOptions
        {
            PipeName = pipeName,
            DatabasePath = dbPath,
            AutoStartDevices = true,
            EnableHotPlugMonitoring = false,
            EnableAndroidSync = false,
            HotPlugConnectRetries = 6,
            HotPlugRetryBaseDelayMs = 60,
            ReconciliationIntervalSeconds = 0,
            StorageFlushIntervalMs = 50
        });

        using var ftdiManager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, new FtdiSnifferOptions { PollIntervalMs = 1 });
        using var deviceMonitor = new DeviceMonitorService(bus.Enumerator);
        await using var persistence = new UartDataPersistenceService(options, NullLogger<UartDataPersistenceService>.Instance);
        using var coordinator = new MultiDongleCoordinator(ftdiManager, deviceMonitor, persistence, options, NullLogger<MultiDongleCoordinator>.Instance);
        using var androidSync = new AndroidSyncHostedService(options, NullLogger<AndroidSyncHostedService>.Instance);
        await using var gateway = new PipeGatewayService(
            options, coordinator, persistence, androidSync,
            NullLogger<PipeGatewayService>.Instance, NullLoggerFactory.Instance);

        persistence.Start();
        gateway.Start();
        await coordinator.StartAsync();

        // Arrange: Subscribe a pipe client to watch DeviceDisconnected and DeviceConnected events.
        using var client = new CoreServicePipeClient(pipeName, TimeSpan.FromSeconds(5));
        var disconnectedSerials = new ConcurrentBag<string>();
        var reconnectedSerials = new ConcurrentBag<string>();
        var threeDisconnected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var threeReconnected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        client.DeviceDisconnected += serial =>
        {
            disconnectedSerials.Add(serial);
            if (disconnectedSerials.Count >= 3)
                threeDisconnected.TrySetResult(true);
        };
        client.DeviceConnected += dto =>
        {
            reconnectedSerials.Add(dto.SerialNumber);
            if (reconnectedSerials.Count >= 3)
                threeReconnected.TrySetResult(true);
        };

        await client.ConnectAsync(TimeSpan.FromSeconds(5));
        await client.SubscribeAsync(new[] { PipeActions.AllDonglesWildcard });

        // Act 1: Trigger FT_IO_ERROR on dongles at array indices 1, 4, and 7; the remaining 6 must stay healthy.
        // Abruptly unplug dongles 2, 5, and 8 mid-stream via FT_IO_ERROR (NO WMI event!)
        int[] unpluggedIndices = [1, 4, 7];
        foreach (int idx in unpluggedIndices)
            dongles[idx].NextGetRxStatus = FTDI.FT_STATUS.FT_IO_ERROR;

        var discDone = await Task.WhenAny(threeDisconnected.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.AreSame(threeDisconnected.Task, discDone, $"Expected 3 DeviceDisconnected pipe events after abrupt USB I/O failure, got {disconnectedSerials.Count}.");
        Assert.AreEqual(6, coordinator.ConnectedDongleCount, "Remaining 6 dongles must stay connected.");

        // Act 2: Simulate Windows PnP arrival before the FTDI driver is ready (`FT_DEVICE_NOT_OPENED` for 120 ms).
        // Simulate hot-plug arrival where FTDI driver is NOT ready yet for 150ms (Windows enumeration race!)
        foreach (int idx in unpluggedIndices)
        {
            dongles[idx].NextGetRxStatus = FTDI.FT_STATUS.FT_OK;
            dongles[idx].OpenStatus = FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
            deviceMonitor.HandleDeviceArrival($@"USB\VID_0403&PID_6001\{profiles[idx].SerialNumber}");
        }

        // Act 3: After 120 ms, make the fake FTDI driver ready so coordinator's retry loop succeeds.
        await Task.Delay(120);
        foreach (int idx in unpluggedIndices)
            dongles[idx].OpenStatus = FTDI.FT_STATUS.FT_OK;

        // Assert: All 3 dongles reconnect and total connected count returns to 9.
        var recDone = await Task.WhenAny(threeReconnected.Task, Task.Delay(TimeSpan.FromSeconds(6)));
        Assert.AreSame(threeReconnected.Task, recDone, $"Expected all 3 hot-plugged dongles to retry & reconnect, got {reconnectedSerials.Count}.");
        Assert.AreEqual(9, coordinator.ConnectedDongleCount, "All 9 dongles must be connected again after delayed hot-plug recovery.");

        coordinator.Stop();
        await persistence.FlushAndStopAsync(CancellationToken.None);
        TryDeleteDb(dbPath);
    }

    /// <summary>
    /// Verifies that if <see cref="PipeGatewayService"/> is disposed (simulating a service
    /// crash/restart) and replaced by a new instance on the same pipe name, the same
    /// <see cref="CoreServicePipeClient"/> detects <c>Disconnected</c>, reconnects cleanly,
    /// re-subscribes, sees all 9 dongles, and immediately receives live packets again.
    /// </summary>
    [TestMethod]
    public async Task PipeClient_UnexpectedCoreServiceRestart_ReconnectsAndResumes9Dongles()
    {
        // Arrange: Boot coordinator with 9 dongles and PipeGatewayService instance #1.
        string dbPath = CreateTempDbPath();
        string pipeName = $"DG_PipeReconnect_{Guid.NewGuid():N}";
        var bus = new FakeFtdiBus();
        var profiles = CreateNineDongleProfiles();
        var dongles = profiles.Select(bus.Register).ToArray();

        var options = Options.Create(new CoreServiceOptions
        {
            PipeName = pipeName,
            DatabasePath = dbPath,
            AutoStartDevices = true,
            EnableHotPlugMonitoring = false,
            EnableAndroidSync = false,
            ReconciliationIntervalSeconds = 0
        });

        using var ftdiManager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, new FtdiSnifferOptions { PollIntervalMs = 1 });
        using var deviceMonitor = new DeviceMonitorService(bus.Enumerator);
        await using var persistence = new UartDataPersistenceService(options, NullLogger<UartDataPersistenceService>.Instance);
        using var coordinator = new MultiDongleCoordinator(ftdiManager, deviceMonitor, persistence, options, NullLogger<MultiDongleCoordinator>.Instance);
        using var androidSync = new AndroidSyncHostedService(options, NullLogger<AndroidSyncHostedService>.Instance);

        persistence.Start();
        await coordinator.StartAsync();

        // Instance #1 of PipeGatewayService
        var gateway1 = new PipeGatewayService(
            options, coordinator, persistence, androidSync,
            NullLogger<PipeGatewayService>.Instance, NullLoggerFactory.Instance);
        gateway1.Start();

        using var client = new CoreServicePipeClient(pipeName, TimeSpan.FromSeconds(5));
        var disconnectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnected += () => disconnectedTcs.TrySetResult(true);

        await client.ConnectAsync(TimeSpan.FromSeconds(5));
        await client.SubscribeAsync(new[] { PipeActions.AllDonglesWildcard });
        Assert.AreEqual(9, (await client.GetDevicesAsync()).Count);

        // Act 1: Dispose gateway #1 abruptly and verify client fires Disconnected.
        // Abruptly stop/dispose gateway #1 (simulates CoreService restart/crash)
        await gateway1.DisposeAsync();

        var discWait = await Task.WhenAny(disconnectedTcs.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.AreSame(disconnectedTcs.Task, discWait, "PipeClient must fire Disconnected when server stops.");
        Assert.IsFalse(client.IsConnected);

        // Act 2: Start gateway #2 on the same pipe name and reconnect using the exact same client instance.
        // Start instance #2 of PipeGatewayService on the same pipe name
        await using var gateway2 = new PipeGatewayService(
            options, coordinator, persistence, androidSync,
            NullLogger<PipeGatewayService>.Instance, NullLoggerFactory.Instance);
        gateway2.Start();

        // Reconnect using the EXACT SAME CoreServicePipeClient instance!
        await client.ConnectAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(client.IsConnected, "CoreServicePipeClient must cleanly reconnect after disconnect.");
        await client.SubscribeAsync(new[] { PipeActions.AllDonglesWildcard });

        var devicesAfterReconnect = await client.GetDevicesAsync();
        Assert.AreEqual(9, devicesAfterReconnect.Count, "All 9 dongles must be visible after pipe reconnect.");

        // Act & Assert 3: Inject a packet on dongle 9 (index 8) and verify live streaming resumes.
        // Verify live packet streaming resumes across the reconnected pipe
        var resumedPacketTcs = new TaskCompletionSource<Esp3PacketDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Esp3PacketReceived += pkt => resumedPacketTcs.TrySetResult(pkt);

        dongles[8].InjectRxPacket(Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x30 }, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, 0x30));

        var resumed = await Task.WhenAny(resumedPacketTcs.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.AreSame(resumedPacketTcs.Task, resumed, "Live ESP3 streaming must resume immediately after pipe reconnect.");
        Assert.AreEqual(profiles[8].SerialNumber, resumedPacketTcs.Task.Result.SerialNumber);

        coordinator.Stop();
        await persistence.FlushAndStopAsync(CancellationToken.None);
        TryDeleteDb(dbPath);
    }

    /// <summary>Best-effort helper to clear SQLite pools and delete temporary `.db`, `-wal`, and `-shm` files.</summary>
    private static void TryDeleteDb(string path)
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + "-wal")) File.Delete(path + "-wal");
            if (File.Exists(path + "-shm")) File.Delete(path + "-shm");
        }
        catch { }
    }
}

