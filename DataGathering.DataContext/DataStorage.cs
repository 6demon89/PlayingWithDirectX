// ============================================================================
// File: DataStorage.cs
// Purpose: Defines the Entity Framework Core (EF Core) database context that
//          connects the application to its local SQLite database file
//          (products.db) and provides helper methods to insert and query data.
// Solution Role: Central data access layer for the entire solution. Used by
//                CoreService, WPF UI, and HttpSyncServer to store and read
//                BLE advertisements, FTDI USB dongles, UART serial frames, and
//                EnOcean sender configurations.
// ============================================================================

using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DataGathering.DataContext;

/// <summary>
/// Entity Framework Core <c>DbContext</c> representing a session with the SQLite database.
/// Think of <c>DbContext</c> as the bridge between C# objects and SQLite tables: it exposes
/// <c>DbSet</c> properties for each table and translates C# LINQ queries into SQL commands.
/// </summary>
public class DataStorage : DbContext
{
    /// <summary>
    /// Thread-safe set of database file paths that have already run one-time SQLite initialization
    /// (WAL mode, indexes, and missing table creation) during this process's lifetime.
    /// <c>static readonly</c> means one shared dictionary across all <c>DataStorage</c> instances;
    /// <c>ConcurrentDictionary</c> allows multiple threads to check/add paths safely without locking errors.
    /// </summary>
    private static readonly ConcurrentDictionary<string, byte> InitializedPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets the full filesystem path to the SQLite database file used by this context instance.
    /// <c>private set</c> means callers outside this class can read <c>Path</c>, while only <c>DataStorage</c> can assign it.
    /// </summary>
    public string Path { get; private set; } = string.Empty;

    /// <summary>
    /// Gets or sets the EF Core table handle (<c>DbSet</c>) for Bluetooth Low Energy advertisement records (<c>BLEDataSet</c> table).
    /// </summary>
    public DbSet<BleAdvertisement> BLEDataSet { get; set; }

    /// <summary>
    /// Gets or sets the EF Core table handle (<c>DbSet</c>) for raw UART serial packets (<c>UartDatas</c> table).
    /// </summary>
    public DbSet<UartData> UartDatas { get; set; }

    /// <summary>
    /// Gets or sets the EF Core table handle (<c>DbSet</c>) for FTDI USB-to-serial receiver devices (<c>FTDIDevices</c> table).
    /// </summary>
    public DbSet<FTDIDevice> FTDIDevices { get; set; }

    /// <summary>
    /// Gets or sets the EF Core table handle (<c>DbSet</c>) for user-configured EnOcean sender metadata (<c>EnOceanSenderConfigs</c> table).
    /// </summary>
    public DbSet<EnOceanSenderConfig> EnOceanSenderConfigs { get; set; }

    /// <summary>
    /// Registers an FTDI receiver device in the database if it does not exist yet, or updates its
    /// firmware metadata if any non-empty fields have changed, and returns its database primary key <c>Id</c>.
    /// Marked <c>async</c> and returns <c>Task&lt;int&gt;</c> so callers can <c>await</c> database I/O without blocking threads.
    /// </summary>
    /// <param name="deviceSerialNumber">Unique FTDI hardware serial number used to locate an existing row.</param>
    /// <param name="appName">Firmware application name reported by the dongle.</param>
    /// <param name="appVer">Firmware version string reported by the dongle.</param>
    /// <param name="frequency">Radio frequency band (for example, &quot;868 MHz&quot;).</param>
    /// <param name="eurID">Unique EnOcean chip identifier (EURID) of the receiver.</param>
    /// <param name="cancellationToken">Optional token allowing the caller to cancel the asynchronous database operation.</param>
    /// <returns>The SQLite integer primary key <c>Id</c> of the created or existing <c>FTDIDevice</c> row.</returns>
    public async Task<int> AddFTDIDevice(
        string deviceSerialNumber,
        string appName,
        string appVer,
        string frequency,
        string eurID,
        CancellationToken cancellationToken = default)
    {
        // Search FTDIDevices for a matching serial number.
        // .AsTracking() temporarily overrides our default NoTracking setting so EF Core watches for property changes below.
        // .ConfigureAwait(false) tells the awaiter it does not need to resume on a UI synchronization context.
        var existing = await FTDIDevices
            .AsTracking()
            .FirstOrDefaultAsync(x => x.SerialNumber == deviceSerialNumber, cancellationToken)
            .ConfigureAwait(false);

        // If no device with this serial number exists yet, insert a brand-new row.
        if (existing is null)
        {
            // Construct a new FTDIDevice entity; "?? string.Empty" replaces null inputs with "".
            var entity = new FTDIDevice
            {
                SerialNumber = deviceSerialNumber,
                AppName = appName ?? string.Empty,
                AppVersion = appVer ?? string.Empty,
                Frequency = frequency ?? string.Empty,
                EurID = eurID ?? string.Empty,
                Data = new()
            };
            // Stage the new entity for insertion and commit it to SQLite so SQLite assigns entity.Id.
            await FTDIDevices.AddAsync(entity, cancellationToken).ConfigureAwait(false);
            await SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return entity.Id;
        }

        // Device already exists: track whether any incoming metadata differs from what is stored.
        bool changed = false;
        if (!string.IsNullOrEmpty(appName) && existing.AppName != appName) { existing.AppName = appName; changed = true; }
        if (!string.IsNullOrEmpty(appVer) && existing.AppVersion != appVer) { existing.AppVersion = appVer; changed = true; }
        if (!string.IsNullOrEmpty(frequency) && existing.Frequency != frequency) { existing.Frequency = frequency; changed = true; }
        if (!string.IsNullOrEmpty(eurID) && existing.EurID != eurID) { existing.EurID = eurID; changed = true; }

        // Only issue an SQL UPDATE to SQLite if at least one field actually changed.
        if (changed)
            await SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Return the primary key of the existing device row.
        return existing.Id;
    }

    /// <summary>
    /// Inserts a single raw UART serial frame associated with an already-registered FTDI device serial number.
    /// </summary>
    /// <param name="data">Raw bytes received over the serial port.</param>
    /// <param name="ftdiSerial">Serial number of the <c>FTDIDevice</c> that received the bytes.</param>
    /// <param name="dateTime">Timestamp when the frame was received.</param>
    /// <param name="cancellationToken">Optional cancellation token for the async database call.</param>
    /// <returns><c>true</c> if the parent device was found and the frame was saved; <c>false</c> if no matching device exists.</returns>
    public async Task<bool> AddUartData(byte[] data, string ftdiSerial, DateTime dateTime, CancellationToken cancellationToken = default)
    {
        // Look up the parent FTDI device by serial number so we can link the foreign key FTDIDeviceId.
        var device = await FTDIDevices
            .FirstOrDefaultAsync(x => x.SerialNumber == ftdiSerial, cancellationToken)
            .ConfigureAwait(false);
        // Guard clause: if the FTDI device has not been registered yet, we cannot link a UartData row to it.
        if (device is null)
            return false;

        // Add the new UartData row to EF Core's change tracker and persist it to SQLite.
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
    /// Inserting many rows at once avoids paying SQLite's disk-commit overhead on every single packet.
    /// </summary>
    /// <param name="records">Read-only list of value tuples containing <c>(DeviceId, RawData, ReceivedAt)</c> for each packet.</param>
    /// <param name="cancellationToken">Optional cancellation token for the async database operation.</param>
    /// <returns>The number of <c>UartData</c> rows inserted into the database.</returns>
    public async Task<int> AddUartDataBatchAsync(
        IReadOnlyList<(int DeviceId, byte[] RawData, DateTime ReceivedAt)> records,
        CancellationToken cancellationToken = default)
    {
        // Guard clause: nothing to write if the batch is empty.
        if (records.Count == 0)
            return 0;

        // Pre-allocate a List sized to records.Count to avoid resizing the internal array while building entities.
        var entities = new List<UartData>(records.Count);
        for (int i = 0; i < records.Count; i++)
        {
            // Deconstruct the tuple (DeviceId, RawData, ReceivedAt) into local variables.
            var (deviceId, rawData, receivedAt) = records[i];
            entities.Add(new UartData
            {
                FTDIDeviceId = deviceId,
                RawData = rawData,
                RecievedAt = receivedAt
            });
        }

        // Stage all entities in one call and write them in one SaveChangesAsync transaction.
        await UartDatas.AddRangeAsync(entities, cancellationToken).ConfigureAwait(false);
        await SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        // Clear EF Core's in-memory change tracker after bulk writes so long-lived contexts do not accumulate memory.
        ChangeTracker.Clear();
        return entities.Count;
    }

    /// <summary>
    /// Queries stored UART frames with optional serial number and time range filters, returning newest records first.
    /// </summary>
    /// <param name="serialNumber">Optional FTDI device serial number to filter by.</param>
    /// <param name="fromUtc">Optional inclusive lower timestamp bound.</param>
    /// <param name="toUtc">Optional inclusive upper timestamp bound.</param>
    /// <param name="limit">Maximum number of rows to return (clamped between 1 and 10,000).</param>
    /// <param name="cancellationToken">Optional cancellation token for the async query.</param>
    /// <returns>A list of matching <c>UartData</c> rows with their related <c>FTDIDevice</c> populated.</returns>
    public async Task<List<UartData>> QueryUartDataAsync(
        string? serialNumber = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int limit = 500,
        CancellationToken cancellationToken = default)
    {
        // Start an IQueryable<UartData>; EF Core builds SQL lazily and does not hit SQLite until ToListAsync() runs.
        // .Include(u => u.FTDIDevice) performs an SQL JOIN so each UartData's parent FTDIDevice property is populated.
        IQueryable<UartData> query = UartDatas.Include(u => u.FTDIDevice);

        // Conditionally append WHERE clauses only for filters the caller actually provided.
        if (!string.IsNullOrWhiteSpace(serialNumber))
            query = query.Where(u => u.FTDIDevice.SerialNumber == serialNumber);
        if (fromUtc.HasValue)
            query = query.Where(u => u.RecievedAt >= fromUtc.Value);
        if (toUtc.HasValue)
            query = query.Where(u => u.RecievedAt <= toUtc.Value);

        // Clamp limit to [1, 10000] to prevent invalid negative limits or huge accidental memory allocations.
        int boundedLimit = Math.Clamp(limit, 1, 10_000);
        // Sort newest-first by Id, cap rows with Take(), and execute the SQL query asynchronously.
        return await query
            .OrderByDescending(u => u.Id)
            .Take(boundedLimit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Queries stored BLE advertisements with optional local timestamp range and incremental ID filters,
    /// returning results in chronological order.
    /// </summary>
    /// <param name="fromLocal">Optional inclusive start local timestamp.</param>
    /// <param name="toLocal">Optional exclusive end local timestamp.</param>
    /// <param name="afterIdExclusive">Optional cursor: only return rows with <c>Id &gt; afterIdExclusive</c> for incremental polling.</param>
    /// <param name="limit">Maximum number of rows to return (clamped between 1 and 10,000).</param>
    /// <param name="cancellationToken">Optional cancellation token for the async query.</param>
    /// <returns>A chronologically ordered list of matching <c>BleAdvertisement</c> records.</returns>
    public async Task<List<BleAdvertisement>> QueryBleDataAsync(
        DateTime? fromLocal = null,
        DateTime? toLocal = null,
        int? afterIdExclusive = null,
        int limit = 1000,
        CancellationToken cancellationToken = default)
    {
        // Start building a deferred LINQ query against the BLEDataSet table.
        IQueryable<BleAdvertisement> query = BLEDataSet;

        // Apply optional time-window and incremental-ID filters.
        if (fromLocal.HasValue)
            query = query.Where(b => b.RecievedAt >= fromLocal.Value);
        if (toLocal.HasValue)
            query = query.Where(b => b.RecievedAt < toLocal.Value);
        if (afterIdExclusive.HasValue)
            query = query.Where(b => b.Id > afterIdExclusive.Value);

        // Clamp limit to a safe range [1, 10000].
        int boundedLimit = Math.Clamp(limit, 1, 10_000);
        // Order chronologically by timestamp (breaking ties by Id), take up to boundedLimit rows, and execute SQL.
        return await query
            .OrderBy(b => b.RecievedAt)
            .ThenBy(b => b.Id)
            .Take(boundedLimit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Initializes a new <c>DataStorage</c> database context pointing at either a custom file path
    /// or the shared system ProgramData location (<c>DataGathering\products.db</c>).
    /// </summary>
    /// <param name="databasePath">Optional explicit SQLite file path; pass <c>null</c> to use the default system data folder.</param>
    public DataStorage(string? databasePath = null)
    {
        // If a custom database path was provided, ensure its parent folder exists and store the path.
        if (!string.IsNullOrWhiteSpace(databasePath))
        {
            string? directory = System.IO.Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrEmpty(directory) && !System.IO.Directory.Exists(directory))
                System.IO.Directory.CreateDirectory(directory);
            Path = databasePath;
        }
        else
        {
            // Otherwise place products.db under Windows CommonApplicationData (typically C:\ProgramData\DataGathering)
            // so background services and desktop apps can share the same database file.
            string pathForSystem = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string dataDirectory = System.IO.Path.Combine(pathForSystem, "DataGathering");
            if (!System.IO.Directory.Exists(dataDirectory))
                System.IO.Directory.CreateDirectory(dataDirectory);
            Path = System.IO.Path.Combine(dataDirectory, "products.db");
        }

        // Run one-time schema creation, SQLite WAL tuning, and index setup for this path.
        EnsureDatabaseInitialized(Path);
    }

    /// <summary>
    /// Ensures the SQLite database file exists, enables WAL (Write-Ahead Logging) for concurrent reads/writes,
    /// and creates performance indexes and any tables missing from older database files.
    /// </summary>
    /// <param name="dbPath">Full path to the SQLite database file.</param>
    private void EnsureDatabaseInitialized(string dbPath)
    {
        // Fast-path check: if this process already initialized this file and it still exists on disk, skip DDL work.
        if (InitializedPaths.ContainsKey(dbPath) && File.Exists(dbPath))
            return;

        try
        {
            // Ask EF Core to create the database and all mapped tables if the file does not exist yet.
            Database.EnsureCreated();
            // Open a raw Microsoft.Data.Sqlite connection (disposed automatically at the end of the using block)
            // to apply SQLite PRAGMA settings and "CREATE ... IF NOT EXISTS" statements.
            using (var connection = new SqliteConnection($"Data Source={dbPath};Default Timeout=5"))
            {
                connection.Open();
                using var cmd = connection.CreateCommand();
                // Raw string literal (""" ... """) lets us write multi-line SQL cleanly without escaping quotes:
                // - journal_mode=WAL lets readers and a writer work concurrently without blocking each other.
                // - synchronous=NORMAL trades extreme power-loss durability for much faster commits under WAL.
                // - busy_timeout=5000 waits up to 5 seconds instead of failing immediately if another process holds a write lock.
                // - Indexes on RecievedAt speed up time-range queries on BLE and UART tables.
                // - EnOceanSenderConfigs table & case-insensitive unique indexes support upgrades from older DBs.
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
        // Record this path as initialized so subsequent DataStorage constructions skip redundant DDL checks.
        InitializedPaths.TryAdd(dbPath, 1);
    }

    /// <summary>
    /// Configures entity constraints and database indexes using EF Core's Fluent API when the model is built.
    /// </summary>
    /// <param name="modelBuilder">EF Core builder used to configure table schemas, keys, and indexes.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Preserve default DbContext model conventions before adding custom rules.
        base.OnModelCreating(modelBuilder);
        // Configure EnOceanSenderConfig so SenderId is mandatory (NOT NULL) and unique across all rows.
        modelBuilder.Entity<EnOceanSenderConfig>(entity =>
        {
            entity.Property(e => e.SenderId).IsRequired();
            entity.HasIndex(e => e.SenderId).IsUnique();
        });
    }

    /// <summary>
    /// Configures the database provider (SQLite) and default query behavior for each <c>DataStorage</c> instance.
    /// </summary>
    /// <param name="optionsBuilder">EF Core options builder used to attach the SQLite connection string and tracking settings.</param>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // Point EF Core at our SQLite file with a 5-second lock timeout and connection pooling enabled.
        optionsBuilder.UseSqlite($"Data Source={Path};Default Timeout=5;Pooling=True");
        // Disable automatic change tracking by default for faster, lower-memory read queries (write methods opt into .AsTracking() when needed).
        optionsBuilder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
    }
}
