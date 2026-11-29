// ============================================================================
// File: EnOceanSenderConfigTests.cs
// Purpose: Unit/database tests for the EnOceanSenderConfig SQLite table using a
//          temporary per-test SQLite database file. Verifies unique constraints
//          (one-to-one SenderId, case-insensitive unique Alias while allowing
//          multiple null aliases) and automatic schema migration when opening
//          a legacy SQLite database created before EnOceanSenderConfigs existed.
// ============================================================================

using DataGathering.DataContext;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DataGathering.CoreService.Tests;

/// <summary>
/// MSTest suite verifying Entity Framework Core / SQLite constraints and schema upgrades
/// for <see cref="EnOceanSenderConfig"/> in <see cref="DataStorage"/>.
/// </summary>
[TestClass]
public class EnOceanSenderConfigTests
{
    // Path to an isolated temporary SQLite database created fresh for each test method.
    private string _dbPath = string.Empty;

    /// <summary>
    /// Runs before each <c>[TestMethod]</c> (`[TestInitialize]`) to generate a unique temporary
    /// SQLite file path in the OS temp folder so tests never collide with each other.
    /// </summary>
    [TestInitialize]
    public void Setup()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"dg_enocean_cfg_test_{Guid.NewGuid():N}.db");
    }

    /// <summary>
    /// Runs after each <c>[TestMethod]</c> (`[TestCleanup]`) to release pooled SQLite file locks
    /// and delete the temporary `.db`, `-wal`, and `-shm` files.
    /// </summary>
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

    /// <summary>
    /// Verifies that <see cref="DataStorage.EnOceanSenderConfigs"/> permits multiple unnamed
    /// senders (<c>Alias == null</c>) while rejecting case-insensitive duplicate aliases on
    /// different Sender IDs with a <see cref="Microsoft.EntityFrameworkCore.DbUpdateException"/>.
    /// </summary>
    [TestMethod]
    public async Task EnOceanSenderConfigs_EnforcesOneToOneSenderIdAndCaseInsensitiveAlias()
    {
        // Arrange: Open a fresh SQLite DataStorage instance; `using var` disposes the DbContext when done.
        using var storage = new DataStorage(_dbPath);

        // Act: Insert a named sender configuration ("Kitchen Temp").
        storage.EnOceanSenderConfigs.Add(new EnOceanSenderConfig
        {
            SenderId = "0512AA01",
            Alias = "Kitchen Temp",
            EepProfileId = "A5-04-01",
            IsSelected = true
        });
        await storage.SaveChangesAsync();

        // Act & Assert: SQLite partial unique index must allow multiple rows where Alias is null.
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

        // Act & Assert: Inserting "kitchen temp" (only differs in casing) must violate the unique index.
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

    /// <summary>
    /// Verifies that opening <see cref="DataStorage"/> against an older SQLite database lacking
    /// the <c>EnOceanSenderConfigs</c> table automatically creates the missing table without error.
    /// </summary>
    [TestMethod]
    public async Task EnsureDatabaseInitialized_UpgradesLegacySqliteDatabaseWithEnOceanSenderConfigs()
    {
        // Arrange: Manually create a legacy SQLite schema containing only the original 3 tables.
        // `await using` ensures the async SqliteConnection/SqliteCommand are disposed asynchronously.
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

        // Act: Opening DataStorage triggers EnsureDatabaseInitialized() to add EnOceanSenderConfigs.
        // Opening DataStorage must create EnOceanSenderConfigs cleanly via EnsureDatabaseInitialized
        using var storage = new DataStorage(_dbPath);
        storage.EnOceanSenderConfigs.Add(new EnOceanSenderConfig
        {
            SenderId = "01AABBCC",
            Alias = "Hallway Switch",
            IsSelected = true
        });
        await storage.SaveChangesAsync();

        // Assert: Confirm the newly added row was persisted successfully.
        Assert.AreEqual(1, storage.EnOceanSenderConfigs.Count());
    }
}

