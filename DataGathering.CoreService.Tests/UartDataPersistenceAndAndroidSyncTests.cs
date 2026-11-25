using DataGathering.CoreService;
using DataGathering.DataContext;
using DataGathering.Pipes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace DataGathering.CoreService.Tests;

[TestClass]
public class UartDataPersistenceAndAndroidSyncTests
{
    private string _dbPath = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"dg_core_test_{Guid.NewGuid():N}.db");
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
    public async Task UartDataPersistence_BatchesMultiDongleRecordsAndQueriesHistory()
    {
        var options = Options.Create(new CoreServiceOptions
        {
            DatabasePath = _dbPath,
            StorageBatchSize = 25,
            StorageFlushIntervalMs = 30
        });

        await using var persistence = new UartDataPersistenceService(
            options,
            NullLogger<UartDataPersistenceService>.Instance);

        persistence.Start();

        var d1 = new EnOceanDongleDevice("FT_D1") { AppName = "USB 300", AppVersion = "2.15.0.0", Frequency = "868.3 MHz", EurID = "01020304" };
        var d2 = new EnOceanDongleDevice("FT_D2") { AppName = "USB 515", AppVersion = "2.16.0.0", Frequency = "868.3 MHz", EurID = "05060708" };

        int id1 = await persistence.EnsureDeviceRegisteredAsync(d1);
        int id2 = await persistence.EnsureDeviceRegisteredAsync(d2);
        Assert.IsTrue(id1 > 0);
        Assert.IsTrue(id2 > 0);
        Assert.AreNotEqual(id1, id2);

        // Enqueue 60 packets across both dongles (tests multi-batch flush + cache hit)
        var baseTime = DateTime.UtcNow;
        for (int i = 0; i < 40; i++)
            Assert.IsTrue(persistence.EnqueueUartData("FT_D1", new byte[] { 0x55, 0x00, 0x01, (byte)i }, baseTime.AddMilliseconds(i)));
        for (int i = 0; i < 20; i++)
            Assert.IsTrue(persistence.EnqueueUartData("FT_D2", new byte[] { 0x55, 0x00, 0x02, (byte)i }, baseTime.AddMilliseconds(i)));

        // Invalid inputs rejected cleanly
        Assert.IsFalse(persistence.EnqueueUartData("", new byte[] { 0x55 }));
        Assert.IsFalse(persistence.EnqueueUartData("FT_D1", Array.Empty<byte>()));

        await persistence.FlushAndStopAsync();
        Assert.AreEqual(60L, persistence.TotalPersistedRecords);

        var d1Rows = await persistence.QueryUartDataAsync(new StoredUartQueryDto { SerialNumber = "FT_D1", Limit = 100 });
        var d2Rows = await persistence.QueryUartDataAsync(new StoredUartQueryDto { SerialNumber = "FT_D2", Limit = 100 });
        var allRows = await persistence.QueryUartDataAsync(new StoredUartQueryDto { Limit = 100 });

        Assert.AreEqual(40, d1Rows.Count);
        Assert.AreEqual(20, d2Rows.Count);
        Assert.AreEqual(60, allRows.Count);
        Assert.IsTrue(d1Rows.All(r => r.SerialNumber == "FT_D1" && r.RawDataHex.StartsWith("550001")));
    }

    [TestMethod]
    public async Task AndroidSyncHostedService_IngestsAndDeduplicatesBleAdvertisements()
    {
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

        var first = await syncService.ProcessPayloadAsync(json);
        Assert.IsTrue(first.IsValid);
        Assert.AreEqual(2, first.InsertedCount);
        CollectionAssert.AreEqual(new long[] { 1001, 1002 }, first.VerifiedIds.ToArray());
        Assert.IsNotNull(pushedStatus);
        Assert.AreEqual(2L, pushedStatus.TotalSyncedTelegrams);

        // Second sync of identical IDs must deduplicate cleanly
        var second = await syncService.ProcessPayloadAsync(json);
        Assert.IsTrue(second.IsValid);
        Assert.AreEqual(0, second.InsertedCount);
        CollectionAssert.AreEqual(new long[] { 1001, 1002 }, second.VerifiedIds.ToArray());

        // Non-array JSON rejected cleanly
        var invalid = await syncService.ProcessPayloadAsync("{\"bad\":true}");
        Assert.IsFalse(invalid.IsValid);

        // Confirm records exist in SQLite
        using var verifyDb = new DataStorage(_dbPath);
        Assert.AreEqual(2, verifyDb.BLEDataSet.Count());
    }

    [TestMethod]
    public async Task DataStorage_CreatesRecievedAtIndexes_AndSupportsZeroLossDateTimeQueries()
    {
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

        var todayStart = new DateTime(2026, 11, 25, 0, 0, 0);
        var weekStart = new DateTime(2026, 11, 23, 0, 0, 0); // Monday

        Assert.AreEqual(3, await CountInRangeAsync(todayStart, todayStart.AddDays(1)), "Today");
        Assert.AreEqual(4, await CountInRangeAsync(weekStart, weekStart.AddDays(7)), "This Week");
        Assert.AreEqual(5, await CountInRangeAsync(null, null), "All Data");
        Assert.AreEqual(2, await CountInRangeAsync(todayStart.AddMinutes(5), todayStart.AddHours(15)), "Custom");
    }
}

