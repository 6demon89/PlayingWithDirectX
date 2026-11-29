using DataGathering.DataContext;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DataGathering.CoreService.Tests;

[TestClass]
public class EnOceanSenderConfigTests
{
    private string _dbPath = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"dg_enocean_cfg_test_{Guid.NewGuid():N}.db");
    }

    [TestCleanup]
    public void Cleanup()
    {
        SqliteConnection.ClearAllPools();
        foreach (string suffix in new[] { "", "-wal", "-shm" })
        {
            string file = _dbPath + suffix;
            if (File.Exists(file))
            {
                try { File.Delete(file); } catch { }
            }
        }
    }

    [TestMethod]
    public async Task EnOceanSenderConfigs_EnforcesOneToOneSenderIdAndCaseInsensitiveAlias()
    {
        using var storage = new DataStorage(_dbPath);

        storage.EnOceanSenderConfigs.Add(new EnOceanSenderConfig
        {
            SenderId = "0512AA01",
            Alias = "Kitchen Temp",
            EepProfileId = "A5-04-01",
            IsSelected = true
        });
        await storage.SaveChangesAsync();

        // Multiple unnamed senders (Alias == null) must be allowed
        storage.EnOceanSenderConfigs.Add(new EnOceanSenderConfig
        {
            SenderId = "0512BB02",
            Alias = null,
            IsSelected = true
        });
        storage.EnOceanSenderConfigs.Add(new EnOceanSenderConfig
        {
            SenderId = "0512CC03",
            Alias = null,
            IsSelected = false
        });
        await storage.SaveChangesAsync();

        // Duplicate Alias (case-insensitive) on a different SenderId must fail unique index
        storage.EnOceanSenderConfigs.Add(new EnOceanSenderConfig
        {
            SenderId = "0512DD04",
            Alias = "kitchen temp",
            IsSelected = true
        });

        await Assert.ThrowsExceptionAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(async () =>
            await storage.SaveChangesAsync());
    }

    [TestMethod]
    public async Task EnsureDatabaseInitialized_UpgradesLegacySqliteDatabaseWithEnOceanSenderConfigs()
    {
        // Create a legacy database missing the EnOceanSenderConfigs table
        await using (var conn = new SqliteConnection($"Data Source={_dbPath}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE FTDIDevices (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SerialNumber TEXT NOT NULL,
                    AppName TEXT NOT NULL DEFAULT '',
                    Frequency TEXT NOT NULL DEFAULT '',
                    AppVersion TEXT NOT NULL DEFAULT '',
                    EurID TEXT NOT NULL DEFAULT ''
                );
                CREATE TABLE UartDatas (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    RawData BLOB NULL,
                    RecievedAt TEXT NOT NULL,
                    FTDIDeviceId INTEGER NOT NULL
                );
                CREATE TABLE BLEDataSet (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    RecievedAt TEXT NOT NULL,
                    DeviceAddress TEXT NOT NULL DEFAULT '',
                    Rssi INTEGER NOT NULL DEFAULT 0,
                    AdvertisementData BLOB NULL,
                    ManufacturerDataHex TEXT NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // Opening DataStorage must create EnOceanSenderConfigs cleanly via EnsureDatabaseInitialized
        using var storage = new DataStorage(_dbPath);
        storage.EnOceanSenderConfigs.Add(new EnOceanSenderConfig
        {
            SenderId = "01AABBCC",
            Alias = "Hallway Switch",
            IsSelected = true
        });
        await storage.SaveChangesAsync();

        Assert.AreEqual(1, storage.EnOceanSenderConfigs.Count());
    }
}

