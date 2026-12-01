// =============================================================================
// File: SqliteBleDataRepository.cs
// Layer: WPF Services (SQLite & Named-Pipe BLE Data Access)
// Purpose:
//   Implements IBleDataRepository to read stored BLE advertisement rows from
//   the shared SQLite database (or via an injected EF Core DataStorage in tests).
//   Includes resilient fallbacks: if direct read-only SQLite access fails due to
//   locking or permissions, it falls back to the background Core Service over a
//   named pipe (with cursor pagination) or SQLite's immutable=1 read-only mode.
// =============================================================================

using System.Globalization;
using System.IO;
using DataGathering.DataContext;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DataGathering.WPF.Services;

/// <summary>
/// Reads stored BLE advertisements from SQLite using fast ADO.NET (<see cref="SqliteCommand"/>),
/// an optional shared EF Core <see cref="DataStorage"/> context, or an <see cref="ICoreServiceClient"/> named-pipe fallback.
/// </summary>
public sealed class SqliteBleDataRepository : IBleDataRepository
{
    /// <summary>
    /// Sentinel watermark returned when direct SQLite access is blocked and the pipe fallback is active,
    /// telling callers to query without an upper ID cap (<c>int.MaxValue</c>).
    /// </summary>
    public const int UnboundedPipeWatermark = int.MaxValue;

    /// <summary>Optional shared Entity Framework Core context (typically supplied in automated tests).</summary>
    private readonly DataStorage? _sharedStorage;

    /// <summary>Optional named-pipe IPC client used when direct SQLite file access fails.</summary>
    private readonly ICoreServiceClient? _coreServiceClient;

    /// <summary>Full path to the SQLite database file (<c>products.db</c>).</summary>
    private readonly string _databasePath;

    /// <summary>Async lock (<see cref="SemaphoreSlim"/> with count 1) serializing database queries on this repository instance.</summary>
    private readonly SemaphoreSlim _dbLock = new(1, 1);

    /// <summary>Standard SQLite read-only connection string (supports WAL concurrent readers).</summary>
    private readonly string _readOnlyConnectionString;

    /// <summary>URI-based <c>immutable=1</c> read-only connection string used as a last-resort snapshot reader when locked.</summary>
    private readonly string _immutableReadOnlyConnectionString;

    /// <summary>Page size (1..10,000) used when paginating historical BLE rows over the named pipe.</summary>
    private readonly int _pipePageSize;

    /// <summary>Atomic flag (<c>0</c> or <c>1</c>) tracking whether database schema creation has already been checked.</summary>
    private int _schemaEnsured;

    /// <summary>Atomic disposal flag (<c>0</c> = active, <c>1</c> = disposed) manipulated via <see cref="Interlocked"/> / <see cref="Volatile"/>.</summary>
    private int _disposed;

    /// <summary>
    /// Gets the resolved file path to the SQLite database.
    /// </summary>
    public string DatabasePath => _databasePath;

    /// <summary>
    /// Initializes a repository targeting a SQLite file path and optional named-pipe fallback client.
    /// </summary>
    /// <param name="databasePath">Optional custom database file path; defaults to <c>%ProgramData%\DataGathering\products.db</c>.</param>
    /// <param name="coreServiceClient">Optional IPC client to query the background service if direct SQLite reads fail.</param>
    /// <param name="pipePageSize">Rows per named-pipe page request (clamped between 1 and 10,000).</param>
    public SqliteBleDataRepository(
        string? databasePath = null,
        ICoreServiceClient? coreServiceClient = null,
        int pipePageSize = 1_000)
    {
        _coreServiceClient = coreServiceClient;
        // Clamp page size to a safe range so callers cannot request 0 or millions of rows per IPC call.
        _pipePageSize = Math.Clamp(pipePageSize, 1, 10_000);
        if (!string.IsNullOrWhiteSpace(databasePath))
        {
            // Use the explicit path provided by the caller.
            _databasePath = databasePath;
        }
        else
        {
            // Default to the shared Windows ProgramData directory where the Windows Service writes telemetry.
            string pathForSystem = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string dataDirectory = Path.Combine(pathForSystem, "DataGathering");
            _databasePath = Path.Combine(dataDirectory, "products.db");
        }

        // Mode=ReadOnly prevents the UI process from taking write locks against the background service.
        _readOnlyConnectionString = $"Data Source={_databasePath};Mode=ReadOnly;Default Timeout=5;Pooling=True";
        _immutableReadOnlyConnectionString = BuildImmutableReadOnlyConnectionString(_databasePath);
    }

    /// <summary>
    /// Initializes a repository backed directly by an existing EF Core <see cref="DataStorage"/> instance (useful for tests).
    /// </summary>
    /// <param name="storage">Pre-configured EF Core <see cref="DataStorage"/> context.</param>
    public SqliteBleDataRepository(DataStorage storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        _sharedStorage = storage;
        _databasePath = storage.Path;
        _pipePageSize = 1_000;
        // Schema is already managed by the caller's DataStorage instance.
        _schemaEnsured = 1;
        _readOnlyConnectionString = $"Data Source={_databasePath};Mode=ReadOnly;Default Timeout=5;Pooling=True";
        _immutableReadOnlyConnectionString = BuildImmutableReadOnlyConnectionString(_databasePath);
    }

    /// <summary>
    /// Builds a SQLite URI connection string with <c>immutable=1</c> so SQLite skips lock/journal checks when reading a locked file.
    /// </summary>
    /// <param name="databasePath">Path to the SQLite database file.</param>
    /// <returns>A SQLite connection string configured for immutable read-only access.</returns>
    private static string BuildImmutableReadOnlyConnectionString(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            return string.Empty;

        try
        {
            // Convert Windows path to a file:// URI because SQLite's immutable=1 query parameter requires URI syntax.
            string fullPath = Path.GetFullPath(databasePath);
            string fileUri = new Uri(fullPath).AbsoluteUri;
            return $"Data Source={fileUri}?immutable=1;Mode=ReadOnly;Default Timeout=5;Pooling=False";
        }
        catch
        {
            // If path-to-URI conversion fails (e.g., unusual test string), fall back to a plain read-only connection string.
            return $"Data Source={databasePath};Mode=ReadOnly;Default Timeout=5;Pooling=False";
        }
    }

    /// <summary>
    /// Creates an empty SQLite database with the expected EF Core schema if the database file does not yet exist on disk.
    /// </summary>
    private void EnsureSchemaInitialized()
    {
        // Fast-path check using Volatile.Read so we skip work after the first initialization.
        if (Volatile.Read(ref _schemaEnsured) != 0)
            return;

        // Only create the database file when running in standalone file mode and the file is absent.
        if (_sharedStorage is null && !File.Exists(_databasePath))
        {
            string? directory = Path.GetDirectoryName(_databasePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            // Constructing DataStorage runs EF Core schema initialization, then 'using' disposes it immediately.
            using var storage = new DataStorage(_databasePath);
        }

        // Mark schema check complete for subsequent calls.
        Volatile.Write(ref _schemaEnsured, 1);
    }

    /// <summary>
    /// Opens a read-only ADO.NET <see cref="SqliteConnection"/> and configures SQLite performance PRAGMAs.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel opening or PRAGMA execution.</param>
    /// <returns>An open <see cref="SqliteConnection"/> ready for querying.</returns>
    private async Task<SqliteConnection> OpenDirectConnectionAsync(CancellationToken cancellationToken)
    {
        EnsureSchemaInitialized();
        var connection = new SqliteConnection(_readOnlyConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var pragma = connection.CreateCommand();
        // Wait up to 5s on write locks, keep temp tables in RAM, and allocate a ~16 MB page cache.
        pragma.CommandText = "PRAGMA busy_timeout=5000; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-16384;";
        await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>
    /// Opens a fallback <c>immutable=1</c> read-only connection that bypasses file locking when standard read-only fails.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel opening.</param>
    /// <returns>An open immutable <see cref="SqliteConnection"/>.</returns>
    private async Task<SqliteConnection> OpenImmutableReadOnlyConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_immutableReadOnlyConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA temp_store=MEMORY; PRAGMA cache_size=-16384;";
        await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>
    /// Returns the largest <c>Id</c> in <c>BLEDataSet</c>, or <c>0</c> if empty, with pipe/immutable fallbacks on read errors.
    /// </summary>
    /// <param name="cancellationToken">Optional token to cancel the query.</param>
    /// <returns>The maximum advertisement row ID, or <see cref="UnboundedPipeWatermark"/> if falling back to the pipe.</returns>
    public async Task<int> GetMaxAdvertisementIdAsync(CancellationToken cancellationToken = default)
    {
        // Reject calls after Dispose() has been invoked.
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // Acquire the async semaphore so only one query uses this repository at a time.
        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            // Path 1: EF Core shared context (used in unit tests).
            if (_sharedStorage is not null)
            {
                return await _sharedStorage.BLEDataSet
                    .Select(item => (int?)item.Id)
                    .MaxAsync(cancellationToken)
                    .ConfigureAwait(false) ?? 0;
            }

            // Path 2: Direct read-only SQLite query using raw SQL for minimal overhead.
            try
            {
                await using var connection = await OpenDirectConnectionAsync(cancellationToken).ConfigureAwait(false);
                await using var cmd = connection.CreateCommand();
                // COALESCE converts SQL NULL (empty table) into 0.
                cmd.CommandText = "SELECT COALESCE(MAX(Id), 0) FROM BLEDataSet;";
                object? scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                return scalar is null or DBNull ? 0 : Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (IsDirectReadFallbackException(ex))
            {
                // Fallback A: If connected to the Core Service pipe, return the unbounded watermark sentinel.
                if (CanFallbackToPipe(_coreServiceClient))
                    return UnboundedPipeWatermark;

                // Fallback B: If the file exists on disk, retry with immutable=1 mode to bypass lock errors.
                if (File.Exists(_databasePath))
                {
                    await using var immutableConn = await OpenImmutableReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
                    await using var cmd = immutableConn.CreateCommand();
                    cmd.CommandText = "SELECT COALESCE(MAX(Id), 0) FROM BLEDataSet;";
                    object? scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    return scalar is null or DBNull ? 0 : Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
                }

                // Neither fallback is available: rethrow the original exception.
                throw;
            }
        }
        finally
        {
            // Always release the semaphore even if an exception or cancellation occurred.
            _dbLock.Release();
        }
    }

    /// <summary>
    /// Queries filtered BLE advertisement projections using EF Core, direct SQLite, named pipe, or immutable SQLite fallback.
    /// </summary>
    /// <param name="startInclusive">Optional lower bound on <c>RecievedAt</c> (inclusive).</param>
    /// <param name="endExclusive">Optional upper bound on <c>RecievedAt</c> (exclusive).</param>
    /// <param name="afterIdExclusive">Optional ID cursor to fetch only rows newer than this ID.</param>
    /// <param name="maxIdInclusive">Upper ID watermark so incremental polling stops at a consistent point.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>Chronologically ordered list of <see cref="BleAdvertisementProjection"/> objects.</returns>
    public async Task<IReadOnlyList<BleAdvertisementProjection>> GetAdvertisementsAsync(
        DateTime? startInclusive,
        DateTime? endExclusive,
        int? afterIdExclusive,
        int maxIdInclusive,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // Serialize repository access via the async semaphore.
        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            // Path 1: Query via injected EF Core DataStorage when available.
            if (_sharedStorage is not null)
            {
                // Build a deferred LINQ query, conditionally appending WHERE filters only when parameters are supplied.
                IQueryable<BleAdvertisement> query = _sharedStorage.BLEDataSet;
                if (startInclusive.HasValue)
                    query = query.Where(item => item.RecievedAt >= startInclusive.Value);
                if (endExclusive.HasValue)
                    query = query.Where(item => item.RecievedAt < endExclusive.Value);
                if (afterIdExclusive.HasValue)
                    query = query.Where(item => item.Id > afterIdExclusive.Value);

                // Project only the columns needed instead of materializing full EF entities, then execute on SQLite.
                var rows = await query
                    .Where(item => item.Id <= maxIdInclusive)
                    .OrderBy(item => item.RecievedAt)
                    .Select(item => new
                    {
                        item.Id,
                        item.RecievedAt,
                        item.DeviceAddress,
                        item.Rssi,
                        item.AdvertisementData,
                        item.ManufacturerDataHex
                    })
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);

                // Convert raw DB columns into lightweight BleAdvertisementProjection records with byte[] payloads.
                return rows
                    .Select(item => new BleAdvertisementProjection(
                        item.Id,
                        item.RecievedAt,
                        item.DeviceAddress,
                        item.Rssi,
                        ResolvePayloadBytes(item.AdvertisementData, item.ManufacturerDataHex)))
                    .ToList();
            }

            // Path 2: Preferred production path — fast direct read-only ADO.NET query.
            try
            {
                await using var connection = await OpenDirectConnectionAsync(cancellationToken).ConfigureAwait(false);
                return await QueryDirectConnectionAsync(
                    connection, startInclusive, endExclusive, afterIdExclusive, maxIdInclusive, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsDirectReadFallbackException(ex))
            {
                // Fallback A: Try asking the Core Service over the named pipe if connected.
                if (CanFallbackToPipe(_coreServiceClient))
                {
                    try
                    {
                        return await QueryViaPipeAsync(
                            startInclusive, endExclusive, afterIdExclusive, maxIdInclusive, cancellationToken).ConfigureAwait(false);
                    }
                    catch when (File.Exists(_databasePath))
                    {
                        // If the pipe call also failed, fall back one more time to an immutable SQLite snapshot read.
                        await using var immutableConn = await OpenImmutableReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
                        return await QueryDirectConnectionAsync(
                            immutableConn, startInclusive, endExclusive, afterIdExclusive, maxIdInclusive, cancellationToken).ConfigureAwait(false);
                    }
                }

                // Fallback B: No pipe available, so try immutable SQLite read directly if the file exists.
                if (File.Exists(_databasePath))
                {
                    await using var immutableConn = await OpenImmutableReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
                    return await QueryDirectConnectionAsync(
                        immutableConn, startInclusive, endExclusive, afterIdExclusive, maxIdInclusive, cancellationToken).ConfigureAwait(false);
                }

                throw;
            }
        }
        finally
        {
            _dbLock.Release();
        }
    }

    /// <summary>
    /// Executes a parameterized SQLite query on an open connection and materializes <see cref="BleAdvertisementProjection"/> rows.
    /// </summary>
    /// <param name="connection">Already-open read-only <see cref="SqliteConnection"/>.</param>
    /// <param name="startInclusive">Optional lower timestamp filter.</param>
    /// <param name="endExclusive">Optional upper timestamp filter.</param>
    /// <param name="afterIdExclusive">Optional ID cursor filter.</param>
    /// <param name="maxIdInclusive">Upper ID watermark filter.</param>
    /// <param name="cancellationToken">Token to cancel the SQL reader.</param>
    /// <returns>Chronologically ordered list of projected BLE advertisements.</returns>
    private static async Task<List<BleAdvertisementProjection>> QueryDirectConnectionAsync(
        SqliteConnection connection,
        DateTime? startInclusive,
        DateTime? endExclusive,
        int? afterIdExclusive,
        int maxIdInclusive,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();

        // Build parameterized SQL dynamically so optional filters are omitted completely when null.
        // Using @parameters prevents SQL injection and lets SQLite reuse query plans.
        var sql = new System.Text.StringBuilder(
            "SELECT Id, RecievedAt, DeviceAddress, Rssi, AdvertisementData, ManufacturerDataHex FROM BLEDataSet WHERE Id <= @maxId");
        cmd.Parameters.AddWithValue("@maxId", maxIdInclusive);

        if (startInclusive.HasValue)
        {
            sql.Append(" AND RecievedAt >= @start");
            cmd.Parameters.AddWithValue("@start", startInclusive.Value);
        }

        if (endExclusive.HasValue)
        {
            sql.Append(" AND RecievedAt < @end");
            cmd.Parameters.AddWithValue("@end", endExclusive.Value);
        }

        if (afterIdExclusive.HasValue)
        {
            sql.Append(" AND Id > @afterId");
            cmd.Parameters.AddWithValue("@afterId", afterIdExclusive.Value);
        }

        sql.Append(" ORDER BY RecievedAt ASC, Id ASC;");
        cmd.CommandText = sql.ToString();

        // Intern repeated MAC address strings in a HashSet so thousands of rows from the same sensor share one string object in RAM.
        var devicePool = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<BleAdvertisementProjection>(1024);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // Column 0: Id, Column 1: RecievedAt.
            int id = reader.GetInt32(0);
            DateTime receivedAt = ReadDateTime(reader, 1);

            // Column 2: DeviceAddress — reuse cached string instance from devicePool if already seen.
            string deviceAddress;
            if (reader.IsDBNull(2))
            {
                deviceAddress = string.Empty;
            }
            else
            {
                string rawAddress = reader.GetString(2);
                if (devicePool.TryGetValue(rawAddress, out string? interned))
                {
                    deviceAddress = interned;
                }
                else
                {
                    devicePool.Add(rawAddress);
                    deviceAddress = rawAddress;
                }
            }

            // Column 3: RSSI (defaults to 0 if NULL in DB).
            int rssi = reader.IsDBNull(3) ? 0 : reader.GetInt32(3);
            // Column 4: AdvertisementData (may be stored as BLOB byte[] or legacy hex text).
            byte[]? rawBytes = null;
            if (!reader.IsDBNull(4))
            {
                object rawVal = reader.GetValue(4);
                if (rawVal is byte[] blob)
                    rawBytes = blob;
                else if (rawVal is string rawHex)
                    rawBytes = ResolvePayloadBytes(null, rawHex);
            }
            // Column 5: ManufacturerDataHex fallback if BLOB AdvertisementData is empty.
            string? manufacturerHex = reader.IsDBNull(5) ? null : reader.GetString(5);
            byte[] advertisementData = ResolvePayloadBytes(rawBytes, manufacturerHex);

            results.Add(new BleAdvertisementProjection(id, receivedAt, deviceAddress, rssi, advertisementData));
        }

        return results;
    }

    /// <summary>Returns <c>true</c> if a Core Service named-pipe client exists and is currently connected.</summary>
    private static bool CanFallbackToPipe(ICoreServiceClient? client) => client is { IsConnected: true };

    /// <summary>Determines whether an exception indicates a file-level SQLite read failure eligible for pipe/immutable fallback.</summary>
    private static bool IsDirectReadFallbackException(Exception ex) =>
        ex is SqliteException or IOException or UnauthorizedAccessException;

    /// <summary>
    /// Pages through stored BLE data over the Core Service named pipe when direct SQLite file reads are blocked.
    /// Handles edge cases where multiple rows share the exact same timestamp across page boundaries.
    /// </summary>
    /// <param name="startInclusive">Optional lower timestamp bound.</param>
    /// <param name="endExclusive">Optional upper timestamp bound.</param>
    /// <param name="afterIdExclusive">Optional ID cursor.</param>
    /// <param name="maxIdInclusive">Upper ID cap.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Sorted and deduplicated list of <see cref="BleAdvertisementProjection"/> records.</returns>
    private async Task<List<BleAdvertisementProjection>> QueryViaPipeAsync(
        DateTime? startInclusive,
        DateTime? endExclusive,
        int? afterIdExclusive,
        int maxIdInclusive,
        CancellationToken cancellationToken)
    {
        int pageSize = _pipePageSize;
        // Safety cap (250 pages) prevents infinite loops if the server keeps returning unexpected batches.
        const int maxPages = 250;

        DateTime? queryFrom = startInclusive;
        DateTime? queryTo = endExclusive;
        int? minIdExclusive = afterIdExclusive;
        int? pageAfterId = minIdExclusive;
        // True when an entire page shared one identical timestamp, requiring ID-cursor draining within that single tick.
        bool drainingSameTimestamp = false;
        DateTime sameTimestampTarget = default;
        // Deduplicate by row Id across overlapping timestamp boundary pages.
        var seenIds = new HashSet<int>();
        var results = new List<BleAdvertisementProjection>(1024);

        for (int page = 0; page < maxPages; page++)
        {
            // Stop once the sliding start timestamp reaches or passes the exclusive end timestamp.
            if (queryTo.HasValue && queryFrom.HasValue && queryFrom.Value >= queryTo.Value)
                break;

            // When draining rows that share one exact timestamp, cap the upper window to 1 tick past that timestamp.
            DateTime? effectiveTo = queryTo;
            if (drainingSameTimestamp)
            {
                DateTime nextTick = sameTimestampTarget.AddTicks(1);
                effectiveTo = queryTo.HasValue && nextTick > queryTo.Value
                    ? queryTo.Value
                    : nextTick;
            }

            // Request one page of BLE DTOs from the Core Service over the named pipe.
            IReadOnlyList<BleAdvertisementDto> batch = await _coreServiceClient!
                .GetStoredBleDataAsync(new StoredBleQueryDto
                {
                    FromLocal = queryFrom,
                    ToLocal = effectiveTo,
                    AfterIdExclusive = pageAfterId,
                    Limit = pageSize
                }, cancellationToken)
                .ConfigureAwait(false);

            if (batch.Count == 0)
            {
                // If we finished draining all rows at sameTimestampTarget, advance past that tick and resume normal paging.
                if (drainingSameTimestamp)
                {
                    drainingSameTimestamp = false;
                    queryFrom = sameTimestampTarget.AddTicks(1);
                    pageAfterId = minIdExclusive;
                    continue;
                }
                // Otherwise no more rows exist in the range.
                break;
            }

            // Project each DTO into BleAdvertisementProjection while honoring maxIdInclusive and deduplicating IDs.
            for (int i = 0; i < batch.Count; i++)
            {
                BleAdvertisementDto dto = batch[i];
                if (dto.Id > maxIdInclusive)
                    continue;
                if (dto.Id > 0 && !seenIds.Add(dto.Id))
                    continue;

                DateTime receivedAt = dto.ReceivedAt.Kind == DateTimeKind.Utc
                    ? dto.ReceivedAt.ToLocalTime()
                    : dto.ReceivedAt;

                string payloadHex = !string.IsNullOrWhiteSpace(dto.AdvertisementDataHex)
                    ? dto.AdvertisementDataHex
                    : dto.ManufacturerDataHex;
                byte[] advertisementData = ResolvePayloadBytes(null, payloadHex);

                results.Add(new BleAdvertisementProjection(
                    dto.Id,
                    receivedAt,
                    dto.DeviceAddress ?? string.Empty,
                    dto.Rssi,
                    advertisementData));
            }

            // A partial page (< pageSize) means there are no more rows in the current window.
            if (batch.Count < pageSize)
            {
                if (drainingSameTimestamp)
                {
                    drainingSameTimestamp = false;
                    queryFrom = sameTimestampTarget.AddTicks(1);
                    pageAfterId = minIdExclusive;
                    continue;
                }
                break;
            }

            // Full page received: advance the pagination cursor for the next page.
            DateTime firstRawTs = batch[0].ReceivedAt;
            DateTime lastRawTs = batch[^1].ReceivedAt;
            int lastId = batch[^1].Id;

            if (drainingSameTimestamp)
            {
                // Advance the ID cursor within the same timestamp tick, or move past the tick if IDs didn't advance.
                if (lastId > (pageAfterId ?? 0))
                {
                    pageAfterId = lastId;
                }
                else
                {
                    drainingSameTimestamp = false;
                    queryFrom = sameTimestampTarget.AddTicks(1);
                    pageAfterId = minIdExclusive;
                }
            }
            else if (lastRawTs > firstRawTs)
            {
                // Normal case: timestamps advanced across the page, so resume from the last timestamp.
                queryFrom = lastRawTs;
                pageAfterId = minIdExclusive;
            }
            else
            {
                // All rows in this full page have the exact same timestamp: switch to ID-cursor draining for this tick.
                drainingSameTimestamp = true;
                sameTimestampTarget = lastRawTs;
                queryFrom = lastRawTs;
                pageAfterId = Math.Max(minIdExclusive ?? 0, lastId);
            }
        }

        // Ensure final result order matches direct SQLite queries (by ReceivedAt, then Id).
        results.Sort(static (a, b) =>
        {
            int cmp = a.ReceivedAt.CompareTo(b.ReceivedAt);
            return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
        });

        return results;
    }

    /// <summary>
    /// Reads a SQLite timestamp column whether stored as an ISO text string or native <see cref="DateTime"/>.
    /// </summary>
    private static DateTime ReadDateTime(SqliteDataReader reader, int ordinal)
    {
        if (reader.GetFieldType(ordinal) == typeof(string))
        {
            string raw = reader.GetString(ordinal);
            // Try invariant round-trip format first, then fall back to current culture.
            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime parsed))
                return parsed;
            if (DateTime.TryParse(raw, CultureInfo.CurrentCulture, DateTimeStyles.None, out DateTime currentParsed))
                return currentParsed;
        }

        return reader.GetDateTime(ordinal);
    }

    /// <summary>
    /// Resolves raw BLE payload bytes, preferring the binary BLOB and falling back to parsing hex text.
    /// </summary>
    /// <param name="rawBytes">Binary byte array from the DB BLOB column (may be <c>null</c> or empty).</param>
    /// <param name="manufacturerDataHex">Hex string fallback (may contain spaces or hyphens).</param>
    /// <returns>Decoded payload bytes, or an empty array if missing or malformed.</returns>
    private static byte[] ResolvePayloadBytes(byte[]? rawBytes, string? manufacturerDataHex)
    {
        // Fast path: binary BLOB already present and non-empty.
        if (rawBytes is { Length: > 0 })
            return rawBytes;

        if (string.IsNullOrWhiteSpace(manufacturerDataHex))
            return Array.Empty<byte>();

        // Strip dashes/spaces and require an even number of hex characters (2 chars per byte).
        string cleaned = manufacturerDataHex.Replace("-", string.Empty).Replace(" ", string.Empty).Trim();
        if (cleaned.Length == 0 || cleaned.Length % 2 != 0)
            return Array.Empty<byte>();

        try
        {
            return Convert.FromHexString(cleaned);
        }
        catch (FormatException)
        {
            // Ignore malformed hex strings rather than crashing the entire batch read.
            return Array.Empty<byte>();
        }
    }

    /// <summary>
    /// Disposes the repository semaphore and any injected <see cref="DataStorage"/> context cleanly.
    /// </summary>
    public void Dispose()
    {
        // Atomically set _disposed to 1; if it was already 1, return immediately (idempotent disposal).
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        // Wait for any in-flight DB query to finish before disposing the shared context and lock.
        _dbLock.Wait();
        try
        {
            _sharedStorage?.Dispose();
        }
        finally
        {
            _dbLock.Release();
            _dbLock.Dispose();
        }
    }
}
