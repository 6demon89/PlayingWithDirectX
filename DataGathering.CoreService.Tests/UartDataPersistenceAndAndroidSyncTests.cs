// ============================================================================
// File: UartDataPersistenceAndAndroidSyncTests.cs
// Purpose: Integration tests for CoreService's SQLite persistence layer and
//          Android BLE HTTP sync server:
//          1) Batched multi-dongle UART frame persistence & history queries
//          2) AndroidSyncHostedService JSON ingestion & duplicate ID skipping
//          3) SQLite RecievedAt indexes & zero-loss DateTime range queries
//          4) HttpSyncServer binding on '+' without admin ACLs, handling both
//             Content-Length and chunked HTTP POSTs via HttpClient
//          5) Exact Android companion app wire-format (STM 550B 0x03DA)
//             without SQLite primary-key collisions + live Named Pipe push
// ============================================================================

using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using DataGathering.CoreService;
using DataGathering.DataContext;
using DataGathering.Pipes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace DataGathering.CoreService.Tests;

/// <summary>
/// MSTest suite covering SQLite batched UART persistence, DateTime index queries,
/// <see cref="HttpSyncServer"/> HTTP endpoints, and <see cref="AndroidSyncHostedService"/>.
/// </summary>
[TestClass]
public class UartDataPersistenceAndAndroidSyncTests
{
    // Isolated temporary SQLite database path per test method.
    private string _dbPath = string.Empty;

    /// <summary>Creates a unique temporary SQLite database file path before each test.</summary>
    [TestInitialize]
    public void Setup()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"dg_core_test_{Guid.NewGuid():N}.db");
    }

    /// <summary>Releases SQLite connection pools and deletes `.db`, `-wal`, and `-shm` files.</summary>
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
    /// Verifies that <see cref="UartDataPersistenceService"/> registers multiple FTDI dongles,
    /// batches 60 enqueued UART frames into SQLite, rejects empty serials/buffers, and supports
    /// per-dongle and unfiltered <see cref="UartDataPersistenceService.QueryUartDataAsync"/> queries.
    /// </summary>
    [TestMethod]
    public async Task UartDataPersistence_BatchesMultiDongleRecordsAndQueriesHistory()
    {
        // Arrange: Configure small batch size (25) and flush interval (30 ms) to force multiple batches.
        var options = Options.Create(new CoreServiceOptions
        {
            DatabasePath = _dbPath,
            StorageBatchSize = 25,
            StorageFlushIntervalMs = 30
        });

        // `await using` ensures async disposal (`DisposeAsync`) when exiting this test method.
        await using var persistence = new UartDataPersistenceService(
            options,
            NullLogger<UartDataPersistenceService>.Instance);

        persistence.Start();

        // Arrange: Register two EnOcean dongles in the FTDIDevices table.
        var d1 = new EnOceanDongleDevice("FT_D1") { AppName = "USB 300", AppVersion = "2.15.0.0", Frequency = "868.3 MHz", EurID = "01020304" };
        var d2 = new EnOceanDongleDevice("FT_D2") { AppName = "USB 515", AppVersion = "2.16.0.0", Frequency = "868.3 MHz", EurID = "05060708" };

        int id1 = await persistence.EnsureDeviceRegisteredAsync(d1);
        int id2 = await persistence.EnsureDeviceRegisteredAsync(d2);
        Assert.IsTrue(id1 > 0);
        Assert.IsTrue(id2 > 0);
        Assert.AreNotEqual(id1, id2);

        // Act: Enqueue 40 frames for FT_D1 and 20 frames for FT_D2 (60 total).
        // Enqueue 60 packets across both dongles (tests multi-batch flush + cache hit)
        var baseTime = DateTime.UtcNow;
        for (int i = 0; i < 40; i++)
            Assert.IsTrue(persistence.EnqueueUartData("FT_D1", new byte[] { 0x55, 0x00, 0x01, (byte)i }, baseTime.AddMilliseconds(i)));
        for (int i = 0; i < 20; i++)
            Assert.IsTrue(persistence.EnqueueUartData("FT_D2", new byte[] { 0x55, 0x00, 0x02, (byte)i }, baseTime.AddMilliseconds(i)));

        // Act & Assert: Empty serial number or empty byte array must be rejected immediately.
        // Invalid inputs rejected cleanly
        Assert.IsFalse(persistence.EnqueueUartData("", new byte[] { 0x55 }));
        Assert.IsFalse(persistence.EnqueueUartData("FT_D1", Array.Empty<byte>()));

        // Act: Flush remaining queued records to SQLite and stop the background writer.
        await persistence.FlushAndStopAsync();
        Assert.AreEqual(60L, persistence.TotalPersistedRecords);

        // Assert: Query by individual serial and across all devices.
        var d1Rows = await persistence.QueryUartDataAsync(new StoredUartQueryDto { SerialNumber = "FT_D1", Limit = 100 });
        var d2Rows = await persistence.QueryUartDataAsync(new StoredUartQueryDto { SerialNumber = "FT_D2", Limit = 100 });
        var allRows = await persistence.QueryUartDataAsync(new StoredUartQueryDto { Limit = 100 });

        Assert.AreEqual(40, d1Rows.Count);
        Assert.AreEqual(20, d2Rows.Count);
        Assert.AreEqual(60, allRows.Count);
        Assert.IsTrue(d1Rows.All(r => r.SerialNumber == "FT_D1" && r.RawDataHex.StartsWith("550001")));
    }

    /// <summary>
    /// Verifies that <see cref="AndroidSyncHostedService.ProcessPayloadAsync"/> parses both hex
    /// string and byte-array <c>advertisementData</c> fields, updates sync status events,
    /// deduplicates repeated Android IDs, and rejects non-array JSON payloads.
    /// </summary>
    [TestMethod]
    public async Task AndroidSyncHostedService_IngestsAndDeduplicatesBleAdvertisements()
    {
        // Arrange: EnableAndroidSync = false skips opening HTTP/UDP sockets while letting us test ProcessPayloadAsync directly.
        var options = Options.Create(new CoreServiceOptions
        {
            DatabasePath = _dbPath,
            EnableAndroidSync = false, // Test direct payload ingestion without requiring admin HTTP URL ACL
            AndroidSyncHttpPort = 5055,
            AndroidSyncDiscoveryPort = 8899
        });

        using var syncService = new AndroidSyncHostedService(
            options,
            NullLogger<AndroidSyncHostedService>.Instance);

        AndroidSyncStatusDto? pushedStatus = null;
        syncService.SyncUpdated += s => pushedStatus = s;

        string json = """
        [
          {
            "id": 1001,
            "deviceAddress": "E2:15:00:01:AA:BB",
            "rssi": -62,
            "receivedAt": "2026-11-23T18:00:00Z",
            "advertisementData": "01020304AABBCCDD"
          },
          {
            "id": 1002,
            "deviceAddress": "E2:15:00:01:CC:DD",
            "rssi": -71,
            "receivedAt": "2026-11-23T18:00:05Z",
            "advertisementData": [1, 2, 3, 4]
          }
        ]
        """;

        // Act & Assert 1: First batch inserts 2 rows, verifies both IDs, and pushes status update.
        var first = await syncService.ProcessPayloadAsync(json);
        Assert.IsTrue(first.IsValid);
        Assert.AreEqual(2, first.InsertedCount);
        CollectionAssert.AreEqual(new long[] { 1001, 1002 }, first.VerifiedIds.ToArray());
        Assert.IsNotNull(pushedStatus);
        Assert.AreEqual(2L, pushedStatus.TotalSyncedTelegrams);

        // Act & Assert 2: Re-sending the same IDs must acknowledge VerifiedIds without re-inserting rows.
        // Second sync of identical IDs must deduplicate cleanly
        var second = await syncService.ProcessPayloadAsync(json);
        Assert.IsTrue(second.IsValid);
        Assert.AreEqual(0, second.InsertedCount);
        CollectionAssert.AreEqual(new long[] { 1001, 1002 }, second.VerifiedIds.ToArray());

        // Act & Assert 3: A JSON object (instead of JSON array) is rejected cleanly.
        // Non-array JSON rejected cleanly
        var invalid = await syncService.ProcessPayloadAsync("{\"bad\":true}");
        Assert.IsFalse(invalid.IsValid);

        // Assert: Confirm exactly 2 rows exist in SQLite BLEDataSet.
        // Confirm records exist in SQLite
        using var verifyDb = new DataStorage(_dbPath);
        Assert.AreEqual(2, verifyDb.BLEDataSet.Count());
    }

    /// <summary>
    /// Verifies that <see cref="DataStorage"/> creates the <c>IX_BLEDataSet_RecievedAt</c> and
    /// <c>IX_UartDatas_RecievedAt</c> SQLite indexes and that parameterized half-open DateTime
    /// range queries (<c>&gt;= start AND &lt; end</c>) return exact boundary counts.
    /// </summary>
    [TestMethod]
    public async Task DataStorage_CreatesRecievedAtIndexes_AndSupportsZeroLossDateTimeQueries()
    {
        // Arrange: Seed 5 BLE rows spanning prior week, Monday of current week, and 3 timestamps on Wednesday.
        using (var storage = new DataStorage(_dbPath))
        {
            var baseDay = new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Unspecified); // Wednesday
            var samples = new[]
            {
                baseDay.AddDays(-10).AddHours(12), // Prior week
                baseDay.AddDays(-2).AddHours(8),   // Monday (This Week)
                baseDay.AddMinutes(5),             // Today start boundary
                baseDay.AddHours(14).AddMinutes(30),
                baseDay.AddHours(23).AddMinutes(59).AddSeconds(59)
            };

            for (int i = 0; i < samples.Length; i++)
            {
                storage.BLEDataSet.Add(new BleAdvertisement
                {
                    RecievedAt = samples[i],
                    DeviceAddress = $"E2:15:00:00:00:{i:X2}",
                    Rssi = -60 - i,
                    AdvertisementData = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, (byte)i },
                    ManufacturerDataHex = "01020304"
                });
            }

            await storage.SaveChangesAsync();
        }

        // Act: Open raw SqliteConnection and inspect sqlite_master to confirm both DateTime indexes exist.
        await using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_dbPath};Default Timeout=5");
        await conn.OpenAsync();

        var indexes = new List<string>();
        await using (var idxCmd = conn.CreateCommand())
        {
            idxCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='index' AND name IN ('IX_BLEDataSet_RecievedAt', 'IX_UartDatas_RecievedAt');";
            await using var reader = await idxCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                indexes.Add(reader.GetString(0));
        }

        CollectionAssert.Contains(indexes, "IX_BLEDataSet_RecievedAt");
        CollectionAssert.Contains(indexes, "IX_UartDatas_RecievedAt");

        // Local async helper function querying row counts inside `[start, end)` using SQL parameters (`@start`, `@end`).
        async Task<int> CountInRangeAsync(DateTime? start, DateTime? end)
        {
            await using var q = conn.CreateCommand();
            var sql = new System.Text.StringBuilder("SELECT COUNT(*) FROM BLEDataSet WHERE 1=1");
            if (start.HasValue)
            {
                sql.Append(" AND RecievedAt >= @start");
                q.Parameters.AddWithValue("@start", start.Value);
            }
            if (end.HasValue)
            {
                sql.Append(" AND RecievedAt < @end");
                q.Parameters.AddWithValue("@end", end.Value);
            }
            q.CommandText = sql.ToString();
            return Convert.ToInt32(await q.ExecuteScalarAsync());
        }

        // Assert: Verify Today (3 rows), This Week (4 rows), All Data (5 rows), and Custom window (2 rows).
        var todayStart = new DateTime(2026, 11, 25, 0, 0, 0);
        var weekStart = new DateTime(2026, 11, 23, 0, 0, 0); // Monday

        Assert.AreEqual(3, await CountInRangeAsync(todayStart, todayStart.AddDays(1)), "Today");
        Assert.AreEqual(4, await CountInRangeAsync(weekStart, weekStart.AddDays(7)), "This Week");
        Assert.AreEqual(5, await CountInRangeAsync(null, null), "All Data");
        Assert.AreEqual(2, await CountInRangeAsync(todayStart.AddMinutes(5), todayStart.AddHours(15)), "Custom");
    }

    /// <summary>
    /// Verifies that <see cref="HttpSyncServer"/> binds wildcard host <c>+</c> on an ephemeral
    /// port (<c>httpPort: 0</c>) without needing administrator URL ACLs, handles both standard
    /// <c>Content-Length</c> and <c>Transfer-Encoding: chunked</c> POSTs, and returns proper HTTP
    /// 405/404/400 error codes.
    /// </summary>
    [TestMethod]
    public async Task HttpSyncServer_ListensWithWildcardWithoutAdmin_HandlesContentLengthChunkedAndErrors()
    {
        // Arrange: Pass port 0 so the OS assigns an available ephemeral TCP port automatically.
        using var server = new HttpSyncServer(
            () => new DataStorage(_dbPath),
            _dbPath,
            httpPort: 0,
            discoveryPort: 0,
            listenHost: "+");

        using var cts = new CancellationTokenSource();
        Task serverTask = server.StartAsync(cts.Token);

        // Wait up to 5s until the TCP listener finishes binding.
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!server.IsListening && DateTime.UtcNow < deadline)
            await Task.Delay(15);

        Assert.IsTrue(server.IsListening, "HttpSyncServer must bind '+' without requiring admin URL ACLs.");
        Assert.IsTrue(server.BoundHttpPort > 0);

        try
        {
            // Arrange: Create an HttpClient pointed at the ephemeral loopback port.
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.BoundHttpPort}") };

            // Act & Assert 1: Standard POST with Content-Length header returns 200 OK and verified_ids=[2001].
            // 1. Standard Content-Length POST
            string payload1 = """
            [
              {
                "id": 2001,
                "deviceAddress": "E2:15:00:AA:11:22",
                "rssi": -61,
                "receivedAt": "2026-11-28T10:00:00Z",
                "advertisementData": "01020304AABBCCDD"
              }
            ]
            """;
            using var resp1 = await http.PostAsync("/api/sync/", new StringContent(payload1, Encoding.UTF8, "application/json"));
            Assert.AreEqual(HttpStatusCode.OK, resp1.StatusCode);
            using var doc1 = JsonDocument.Parse(await resp1.Content.ReadAsStringAsync());
            Assert.AreEqual("verified", doc1.RootElement.GetProperty("status").GetString());
            Assert.AreEqual(2001L, doc1.RootElement.GetProperty("verified_ids")[0].GetInt64());

            // Act & Assert 2: Chunked Transfer-Encoding POST (matches Android OkHttp streaming) returns 200 OK and verified_ids=[2002].
            // 2. Chunked Transfer-Encoding POST (StreamContent with unknown length forces chunked transfer)
            string payload2 = """
            [
              {
                "id": 2002,
                "deviceAddress": "E2:15:00:AA:11:33",
                "rssi": -68,
                "receivedAt": "2026-11-28T10:01:00Z",
                "advertisementData": "11223344"
              }
            ]
            """;
            using var chunkStream = new MemoryStream(Encoding.UTF8.GetBytes(payload2));
            using var chunkReq = new HttpRequestMessage(HttpMethod.Post, "/api/sync")
            {
                Content = new StreamContent(chunkStream)
            };
            chunkReq.Headers.TransferEncodingChunked = true;
            using var resp2 = await http.SendAsync(chunkReq);
            Assert.AreEqual(HttpStatusCode.OK, resp2.StatusCode);
            using var doc2 = JsonDocument.Parse(await resp2.Content.ReadAsStringAsync());
            Assert.AreEqual("verified", doc2.RootElement.GetProperty("status").GetString());
            Assert.AreEqual(2002L, doc2.RootElement.GetProperty("verified_ids")[0].GetInt64());

            // Act & Assert 3: Verify HTTP error status codes for GET (405), unknown route (404), and invalid JSON body (400).
            // 3. Method / Route / Invalid JSON checks
            using var getResp = await http.GetAsync("/api/sync/");
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, getResp.StatusCode);

            using var notFoundResp = await http.PostAsync("/other", new StringContent("[]", Encoding.UTF8, "application/json"));
            Assert.AreEqual(HttpStatusCode.NotFound, notFoundResp.StatusCode);

            using var badResp = await http.PostAsync("/api/sync/", new StringContent("{\"bad\":true}", Encoding.UTF8, "application/json"));
            Assert.AreEqual(HttpStatusCode.BadRequest, badResp.StatusCode);

            // Assert: Both valid POST payloads persisted to SQLite.
            using var verifyDb = new DataStorage(_dbPath);
            Assert.AreEqual(2, verifyDb.BLEDataSet.Count());
        }
        finally
        {
            cts.Cancel();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
            Assert.IsFalse(server.IsListening);
        }
    }

    /// <summary>
    /// Verifies that <see cref="AndroidSyncHostedService"/> starts cleanly with
    /// <c>AndroidSyncListenHost = "+"</c> without throwing an <c>Access Denied</c> HTTP
    /// listener error.
    /// </summary>
    [TestMethod]
    public async Task AndroidSyncHostedService_StartsSuccessfullyWithWildcardListenHost()
    {
        // Arrange: Enable Android sync on ephemeral ports (0) with wildcard listen host "+".
        var options = Options.Create(new CoreServiceOptions
        {
            DatabasePath = _dbPath,
            EnableAndroidSync = true,
            AndroidSyncHttpPort = 0,
            AndroidSyncDiscoveryPort = 0,
            AndroidSyncListenHost = "+"
        });

        using var hosted = new AndroidSyncHostedService(options, NullLogger<AndroidSyncHostedService>.Instance);
        // Act: Start the hosted service and wait up to 5 seconds for IsRunning to become true.
        await hosted.StartAsync(CancellationToken.None);

        try
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (!hosted.GetStatus().IsRunning && DateTime.UtcNow < deadline)
                await Task.Delay(20);

            // Assert: Confirm running state and no startup exception.
            var status = hosted.GetStatus();
            Assert.IsTrue(status.IsRunning, $"Expected AndroidSyncHostedService to listen without Access Denied; LastError={status.LastError}");
            Assert.IsNull(status.LastError);
        }
        finally
        {
            await hosted.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// End-to-end compatibility test matching the exact JSON payload produced by the Android
    /// <c>geminiTestBLE</c> companion app (including <c>id = 1</c> when SQLite row <c>Id = 1</c>
    /// is already taken by a local BLE advertisement, and <c>rawPayloadHex</c> without
    /// <c>advertisementData</c>), verifying zero PK collision, deduplication, and live Named Pipe push.
    /// </summary>
    [TestMethod]
    public async Task AndroidAppWireFormat_ExactGeminiTestBlePayload_NoPkCollision_DecodesAndPushesLive()
    {
        // Arrange 1: Seed a local Windows BLE record so SQLite auto-increment Id=1 is already occupied.
        // 1. Pre-insert a local BLE record so SQLite Id = 1 is already occupied
        byte[] localBytes = { 0xAA, 0xBB, 0xCC, 0xDD, 0x11, 0x22, 0x33, 0x44 };
        using (var seedDb = new DataStorage(_dbPath))
        {
            seedDb.BLEDataSet.Add(new BleAdvertisement
            {
                RecievedAt = DateTime.Now.AddMinutes(-10),
                DeviceAddress = "E2:15:00:00:00:01",
                Rssi = -75,
                AdvertisementData = localBytes,
                ManufacturerDataHex = Convert.ToHexString(localBytes)
            });
            await seedDb.SaveChangesAsync();
        }

        // Arrange: Build an exact EnOcean STM 550B 0x03DA sensor payload and legacy Android JSON without "advertisementData".
        // Exact EnOcean STM 550B 0x03DA payload:
        // Seq=01000000, Temp=0x40 2909 (23.45C), Hum=0x06 61 (48.5%), Lux=0x45 5E01 (350lx),
        // Volt=0x41 0C17 (2950mV), Magnet=0x23 02 (Closed), MIC=AABBCCDD
        const string stm550bHex = "010000004029090661455E01410C172302AABBCCDD";
        byte[] expectedBytes = Convert.FromHexString(stm550bHex);
        long epochMs1 = new DateTimeOffset(2026, 11, 28, 14, 15, 30, 250, TimeSpan.Zero).ToUnixTimeMilliseconds();
        DateTime expectedLocal1 = DateTimeOffset.FromUnixTimeMilliseconds(epochMs1).LocalDateTime;

        // Exact legacy JSON schema produced by geminiTestBLE/NetworkSyncManager.kt WITHOUT "advertisementData"
        string androidJson1 = $$"""
        [
          {
            "id": 1,
            "deviceAddress": "E2:15:00:12:34:56",
            "deviceName": "EnOcean Sensor",
            "rssi": -59,
            "timestamp": {{epochMs1}},
            "receivedAt": "{{DateTimeOffset.FromUnixTimeMilliseconds(epochMs1):O}}",
            "sequenceCounter": 1,
            "rawPayloadHex": "{{stm550bHex}}",
            "manufacturerDataHex": "{{stm550bHex}}",
            "temperature": 23.45,
            "humidity": 48.5,
            "illuminance": 350.0,
            "magnetState": "Closed",
            "voltage": 2.95,
            "securityMacHex": "AABBCCDD"
          }
        ]
        """;

        // Act & Assert 2: POST androidJson1 (Android id=1) via HttpSyncServer; SQLite assigns Id=2 with no PK collision.
        // 2. Test HttpSyncServer HTTP POST end-to-end without PK collision
        using (var server = new HttpSyncServer(
            () => new DataStorage(_dbPath),
            _dbPath,
            httpPort: 0,
            discoveryPort: 0,
            listenHost: "+"))
        {
            using var cts = new CancellationTokenSource();
            Task serverTask = server.StartAsync(cts.Token);

            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (!server.IsListening && DateTime.UtcNow < deadline)
                await Task.Delay(15);

            Assert.IsTrue(server.IsListening);

            try
            {
                using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.BoundHttpPort}") };

                using var resp = await http.PostAsync("/api/sync/", new StringContent(androidJson1, Encoding.UTF8, "application/json"));
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                Assert.AreEqual("verified", doc.RootElement.GetProperty("status").GetString());
                Assert.AreEqual(1L, doc.RootElement.GetProperty("verified_ids")[0].GetInt64());

                // Verify both records coexist in SQLite (Id=1 local untouched, Id=2 Android row with non-null bytes)
                using (var db = new DataStorage(_dbPath))
                {
                    var all = db.BLEDataSet.OrderBy(b => b.Id).ToList();
                    Assert.AreEqual(2, all.Count);
                    Assert.AreEqual(1, all[0].Id);
                    Assert.AreEqual("E2:15:00:00:00:01", all[0].DeviceAddress);

                    Assert.AreEqual(2, all[1].Id);
                    Assert.AreEqual("E2:15:00:12:34:56", all[1].DeviceAddress);
                    Assert.AreEqual(expectedLocal1, all[1].RecievedAt);
                    Assert.AreEqual(stm550bHex, all[1].ManufacturerDataHex);
                    CollectionAssert.AreEqual(expectedBytes, all[1].AdvertisementData);
                }

                // Act & Assert: Re-POSTing the identical batch acknowledges id=1 without inserting a duplicate row.
                // Re-POST exact same JSON batch -> verified_ids returns [1], still only 2 rows in SQLite
                using var dupResp = await http.PostAsync("/api/sync/", new StringContent(androidJson1, Encoding.UTF8, "application/json"));
                Assert.AreEqual(HttpStatusCode.OK, dupResp.StatusCode);
                using var dupDoc = JsonDocument.Parse(await dupResp.Content.ReadAsStringAsync());
                Assert.AreEqual("verified", dupDoc.RootElement.GetProperty("status").GetString());
                Assert.AreEqual(1L, dupDoc.RootElement.GetProperty("verified_ids")[0].GetInt64());

                using (var db = new DataStorage(_dbPath))
                {
                    Assert.AreEqual(2, db.BLEDataSet.Count());
                }
            }
            finally
            {
                cts.Cancel();
                try { await serverTask.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
            }
        }

        // Act & Assert 3: Start a CoreService Named Pipe gateway and confirm AndroidSyncHostedService pushes
        // a second Android packet (id=2) live to a connected CoreServicePipeClient with populated hex bytes.
        // 3. Verify AndroidSyncHostedService -> PipeGatewayService -> CoreServicePipeClient live push
        string pipeName = $"DataGathering.AndroidWirePipe.{Guid.NewGuid():N}";
        var bus = new UARTLib.Tests.FakeFtdiBus();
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

        using var ftdiManager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, new FtdiSnifferOptions { PollIntervalMs = 1 });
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
        await worker.StartAsync(CancellationToken.None);

        try
        {
            using var wpfClient = new CoreServicePipeClient(pipeName, TimeSpan.FromSeconds(5));
            await wpfClient.ConnectAsync(TimeSpan.FromSeconds(5));
            await wpfClient.SubscribeAsync(new[] { PipeActions.AllDonglesWildcard });

            BleAdvertisementDto? liveDto = null;
            var liveSignal = new ManualResetEventSlim(false);
            wpfClient.BleAdvertisementsReceived += batch =>
            {
                if (batch.Count > 0)
                {
                    liveDto = batch[0];
                    liveSignal.Set();
                }
            };

            long epochMs2 = epochMs1 + 5000;
            string androidJson2 = $$"""
            [
              {
                "id": 2,
                "deviceAddress": "E2:15:00:12:34:56",
                "rssi": -56,
                "timestamp": {{epochMs2}},
                "receivedAt": "{{DateTimeOffset.FromUnixTimeMilliseconds(epochMs2):O}}",
                "rawPayloadHex": "{{stm550bHex}}",
                "manufacturerDataHex": "{{stm550bHex}}"
              }
            ]
            """;

            var pipeSyncResult = await androidSync.ProcessPayloadAsync(androidJson2);
            Assert.IsTrue(pipeSyncResult.IsValid);
            Assert.AreEqual(1, pipeSyncResult.InsertedCount);
            CollectionAssert.AreEqual(new long[] { 2L }, pipeSyncResult.VerifiedIds.ToArray());

            Assert.IsTrue(liveSignal.Wait(TimeSpan.FromSeconds(3)), "Expected live BleAdvertisementDto over NamedPipe.");
            Assert.IsNotNull(liveDto);
            Assert.AreEqual(stm550bHex, liveDto.AdvertisementDataHex);
            Assert.AreEqual(stm550bHex, liveDto.ManufacturerDataHex);
            Assert.AreEqual("E2:15:00:12:34:56", liveDto.DeviceAddress);
            Assert.AreEqual(-56, liveDto.Rssi);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }
}

