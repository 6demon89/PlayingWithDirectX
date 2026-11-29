using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DataGathering.DataContext;

public class DataStorage : DbContext
{
    private static readonly ConcurrentDictionary<string, byte> InitializedPaths = new(StringComparer.OrdinalIgnoreCase);

    public string Path { get; private set; } = string.Empty;

    public DbSet<BleAdvertisement> BLEDataSet { get; set; }
    public DbSet<UartData> UartDatas { get; set; }
    public DbSet<FTDIDevice> FTDIDevices { get; set; }
    public DbSet<EnOceanSenderConfig> EnOceanSenderConfigs { get; set; }

    public async Task<int> AddFTDIDevice(
        string deviceSerialNumber,
        string appName,
        string appVer,
        string frequency,
        string eurID,
        CancellationToken cancellationToken = default)
    {
        var existing = await FTDIDevices
            .AsTracking()
            .FirstOrDefaultAsync(x => x.SerialNumber == deviceSerialNumber, cancellationToken)
            .ConfigureAwait(false);

        if (existing is null)
        {
            var entity = new FTDIDevice
            {
                SerialNumber = deviceSerialNumber,
                AppName = appName ?? string.Empty,
                AppVersion = appVer ?? string.Empty,
                Frequency = frequency ?? string.Empty,
                EurID = eurID ?? string.Empty,
                Data = new()
            };
            await FTDIDevices.AddAsync(entity, cancellationToken).ConfigureAwait(false);
            await SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return entity.Id;
        }

        bool changed = false;
        if (!string.IsNullOrEmpty(appName) && existing.AppName != appName) { existing.AppName = appName; changed = true; }
        if (!string.IsNullOrEmpty(appVer) && existing.AppVersion != appVer) { existing.AppVersion = appVer; changed = true; }
        if (!string.IsNullOrEmpty(frequency) && existing.Frequency != frequency) { existing.Frequency = frequency; changed = true; }
        if (!string.IsNullOrEmpty(eurID) && existing.EurID != eurID) { existing.EurID = eurID; changed = true; }

        if (changed)
            await SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return existing.Id;
    }

    public async Task<bool> AddUartData(byte[] data, string ftdiSerial, DateTime dateTime, CancellationToken cancellationToken = default)
    {
        var device = await FTDIDevices
            .FirstOrDefaultAsync(x => x.SerialNumber == ftdiSerial, cancellationToken)
            .ConfigureAwait(false);
        if (device is null)
            return false;

        await UartDatas.AddAsync(new UartData
        {
            RawData = data,
            RecievedAt = dateTime,
            FTDIDeviceId = device.Id
        }, cancellationToken).ConfigureAwait(false);

        await SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// High-throughput batched insert of UART packets in a single SQLite transaction.
    /// </summary>
    public async Task<int> AddUartDataBatchAsync(
        IReadOnlyList<(int DeviceId, byte[] RawData, DateTime ReceivedAt)> records,
        CancellationToken cancellationToken = default)
    {
        if (records.Count == 0)
            return 0;

        var entities = new List<UartData>(records.Count);
        for (int i = 0; i < records.Count; i++)
        {
            var (deviceId, rawData, receivedAt) = records[i];
            entities.Add(new UartData
            {
                FTDIDeviceId = deviceId,
                RawData = rawData,
                RecievedAt = receivedAt
            });
        }

        await UartDatas.AddRangeAsync(entities, cancellationToken).ConfigureAwait(false);
        await SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        ChangeTracker.Clear();
        return entities.Count;
    }

    /// <summary>
    /// Queries stored UART frames with optional serial number and time range filters.
    /// </summary>
    public async Task<List<UartData>> QueryUartDataAsync(
        string? serialNumber = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int limit = 500,
        CancellationToken cancellationToken = default)
    {
        IQueryable<UartData> query = UartDatas.Include(u => u.FTDIDevice);

        if (!string.IsNullOrWhiteSpace(serialNumber))
            query = query.Where(u => u.FTDIDevice.SerialNumber == serialNumber);
        if (fromUtc.HasValue)
            query = query.Where(u => u.RecievedAt >= fromUtc.Value);
        if (toUtc.HasValue)
            query = query.Where(u => u.RecievedAt <= toUtc.Value);

        int boundedLimit = Math.Clamp(limit, 1, 10_000);
        return await query
            .OrderByDescending(u => u.Id)
            .Take(boundedLimit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Queries stored BLE advertisements with optional local timestamp range and incremental ID filters.
    /// </summary>
    public async Task<List<BleAdvertisement>> QueryBleDataAsync(
        DateTime? fromLocal = null,
        DateTime? toLocal = null,
        int? afterIdExclusive = null,
        int limit = 1000,
        CancellationToken cancellationToken = default)
    {
        IQueryable<BleAdvertisement> query = BLEDataSet;

        if (fromLocal.HasValue)
            query = query.Where(b => b.RecievedAt >= fromLocal.Value);
        if (toLocal.HasValue)
            query = query.Where(b => b.RecievedAt < toLocal.Value);
        if (afterIdExclusive.HasValue)
            query = query.Where(b => b.Id > afterIdExclusive.Value);

        int boundedLimit = Math.Clamp(limit, 1, 10_000);
        return await query
            .OrderBy(b => b.RecievedAt)
            .ThenBy(b => b.Id)
            .Take(boundedLimit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public DataStorage(string? databasePath = null)
    {
        if (!string.IsNullOrWhiteSpace(databasePath))
        {
            string? directory = System.IO.Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrEmpty(directory) && !System.IO.Directory.Exists(directory))
                System.IO.Directory.CreateDirectory(directory);
            Path = databasePath;
        }
        else
        {
            string pathForSystem = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string dataDirectory = System.IO.Path.Combine(pathForSystem, "DataGathering");
            if (!System.IO.Directory.Exists(dataDirectory))
                System.IO.Directory.CreateDirectory(dataDirectory);
            Path = System.IO.Path.Combine(dataDirectory, "products.db");
        }

        EnsureDatabaseInitialized(Path);
    }

    private void EnsureDatabaseInitialized(string dbPath)
    {
        if (InitializedPaths.ContainsKey(dbPath) && File.Exists(dbPath))
            return;

        try
        {
            Database.EnsureCreated();
            using (var connection = new SqliteConnection($"Data Source={dbPath};Default Timeout=5"))
            {
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    PRAGMA journal_mode=WAL;
                    PRAGMA synchronous=NORMAL;
                    PRAGMA busy_timeout=5000;
                    CREATE INDEX IF NOT EXISTS IX_BLEDataSet_RecievedAt ON BLEDataSet(RecievedAt);
                    CREATE INDEX IF NOT EXISTS IX_UartDatas_RecievedAt ON UartDatas(RecievedAt);
                    CREATE TABLE IF NOT EXISTS EnOceanSenderConfigs (
                        Id INTEGER NOT NULL CONSTRAINT PK_EnOceanSenderConfigs PRIMARY KEY AUTOINCREMENT,
                        SenderId TEXT NOT NULL,
                        Alias TEXT NULL,
                        EepProfileId TEXT NULL,
                        IsSelected INTEGER NOT NULL DEFAULT 1,
                        Notes TEXT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL
                    );
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_EnOceanSenderConfigs_SenderId
                        ON EnOceanSenderConfigs(SenderId COLLATE NOCASE);
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_EnOceanSenderConfigs_Alias
                        ON EnOceanSenderConfigs(Alias COLLATE NOCASE)
                        WHERE Alias IS NOT NULL AND TRIM(Alias) <> '';
                    """;
                cmd.ExecuteNonQuery();
            }
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 8 && File.Exists(dbPath))
        {
            // Existing database is read-only for the current process (e.g. WPF reading CoreService's ProgramData DB).
            // Skip write DDL and allow read queries to proceed.
        }
        InitializedPaths.TryAdd(dbPath, 1);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<EnOceanSenderConfig>(entity =>
        {
            entity.Property(e => e.SenderId).IsRequired();
            entity.HasIndex(e => e.SenderId).IsUnique();
        });
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.UseSqlite($"Data Source={Path};Default Timeout=5;Pooling=True");
        optionsBuilder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
    }
}
