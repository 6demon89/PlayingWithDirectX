using System.Globalization;
using System.IO;
using DataGathering.DataContext;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DataGathering.WPF.Services;

public sealed class SqliteBleDataRepository : IBleDataRepository
{
    public const int UnboundedPipeWatermark = int.MaxValue;

    private readonly DataStorage? _sharedStorage;
    private readonly ICoreServiceClient? _coreServiceClient;
    private readonly string _databasePath;
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private readonly string _readOnlyConnectionString;
    private readonly string _immutableReadOnlyConnectionString;
    private readonly int _pipePageSize;
    private int _schemaEnsured;
    private int _disposed;

    public string DatabasePath => _databasePath;

    public SqliteBleDataRepository(
        string? databasePath = null,
        ICoreServiceClient? coreServiceClient = null,
        int pipePageSize = 1_000)
    {
        _coreServiceClient = coreServiceClient;
        _pipePageSize = Math.Clamp(pipePageSize, 1, 10_000);
        if (!string.IsNullOrWhiteSpace(databasePath))
        {
            _databasePath = databasePath;
        }
        else
        {
            string pathForSystem = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string dataDirectory = Path.Combine(pathForSystem, "DataGathering");
            _databasePath = Path.Combine(dataDirectory, "products.db");
        }

        _readOnlyConnectionString = $"Data Source={_databasePath};Mode=ReadOnly;Default Timeout=5;Pooling=True";
        _immutableReadOnlyConnectionString = BuildImmutableReadOnlyConnectionString(_databasePath);
    }

    public SqliteBleDataRepository(DataStorage storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        _sharedStorage = storage;
        _databasePath = storage.Path;
        _pipePageSize = 1_000;
        _schemaEnsured = 1;
        _readOnlyConnectionString = $"Data Source={_databasePath};Mode=ReadOnly;Default Timeout=5;Pooling=True";
        _immutableReadOnlyConnectionString = BuildImmutableReadOnlyConnectionString(_databasePath);
    }

    private static string BuildImmutableReadOnlyConnectionString(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            return string.Empty;

        try
        {
            string fullPath = Path.GetFullPath(databasePath);
            string fileUri = new Uri(fullPath).AbsoluteUri;
            return $"Data Source={fileUri}?immutable=1;Mode=ReadOnly;Default Timeout=5;Pooling=False";
        }
        catch
        {
            return $"Data Source={databasePath};Mode=ReadOnly;Default Timeout=5;Pooling=False";
        }
    }

    private void EnsureSchemaInitialized()
    {
        if (Volatile.Read(ref _schemaEnsured) != 0)
            return;

        if (_sharedStorage is null && !File.Exists(_databasePath))
        {
            string? directory = Path.GetDirectoryName(_databasePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            using var storage = new DataStorage(_databasePath);
        }

        Volatile.Write(ref _schemaEnsured, 1);
    }

    private async Task<SqliteConnection> OpenDirectConnectionAsync(CancellationToken cancellationToken)
    {
        EnsureSchemaInitialized();
        var connection = new SqliteConnection(_readOnlyConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-16384;";
        await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private async Task<SqliteConnection> OpenImmutableReadOnlyConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_immutableReadOnlyConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA temp_store=MEMORY; PRAGMA cache_size=-16384;";
        await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    public async Task<int> GetMaxAdvertisementIdAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_sharedStorage is not null)
            {
                return await _sharedStorage.BLEDataSet
                    .Select(item => (int?)item.Id)
                    .MaxAsync(cancellationToken)
                    .ConfigureAwait(false) ?? 0;
            }

            try
            {
                await using var connection = await OpenDirectConnectionAsync(cancellationToken).ConfigureAwait(false);
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT COALESCE(MAX(Id), 0) FROM BLEDataSet;";
                object? scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                return scalar is null or DBNull ? 0 : Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (IsDirectReadFallbackException(ex))
            {
                if (CanFallbackToPipe(_coreServiceClient))
                    return UnboundedPipeWatermark;

                if (File.Exists(_databasePath))
                {
                    await using var immutableConn = await OpenImmutableReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
                    await using var cmd = immutableConn.CreateCommand();
                    cmd.CommandText = "SELECT COALESCE(MAX(Id), 0) FROM BLEDataSet;";
                    object? scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    return scalar is null or DBNull ? 0 : Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
                }

                throw;
            }
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<IReadOnlyList<BleAdvertisementProjection>> GetAdvertisementsAsync(
        DateTime? startInclusive,
        DateTime? endExclusive,
        int? afterIdExclusive,
        int maxIdInclusive,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            if (_sharedStorage is not null)
            {
                IQueryable<BleAdvertisement> query = _sharedStorage.BLEDataSet;
                if (startInclusive.HasValue)
                    query = query.Where(item => item.RecievedAt >= startInclusive.Value);
                if (endExclusive.HasValue)
                    query = query.Where(item => item.RecievedAt < endExclusive.Value);
                if (afterIdExclusive.HasValue)
                    query = query.Where(item => item.Id > afterIdExclusive.Value);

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

                return rows
                    .Select(item => new BleAdvertisementProjection(
                        item.Id,
                        item.RecievedAt,
                        item.DeviceAddress,
                        item.Rssi,
                        ResolvePayloadBytes(item.AdvertisementData, item.ManufacturerDataHex)))
                    .ToList();
            }

            try
            {
                await using var connection = await OpenDirectConnectionAsync(cancellationToken).ConfigureAwait(false);
                return await QueryDirectConnectionAsync(
                    connection, startInclusive, endExclusive, afterIdExclusive, maxIdInclusive, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsDirectReadFallbackException(ex))
            {
                if (CanFallbackToPipe(_coreServiceClient))
                {
                    try
                    {
                        return await QueryViaPipeAsync(
                            startInclusive, endExclusive, afterIdExclusive, maxIdInclusive, cancellationToken).ConfigureAwait(false);
                    }
                    catch when (File.Exists(_databasePath))
                    {
                        await using var immutableConn = await OpenImmutableReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
                        return await QueryDirectConnectionAsync(
                            immutableConn, startInclusive, endExclusive, afterIdExclusive, maxIdInclusive, cancellationToken).ConfigureAwait(false);
                    }
                }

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

    private static async Task<List<BleAdvertisementProjection>> QueryDirectConnectionAsync(
        SqliteConnection connection,
        DateTime? startInclusive,
        DateTime? endExclusive,
        int? afterIdExclusive,
        int maxIdInclusive,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();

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

        var devicePool = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<BleAdvertisementProjection>(1024);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            int id = reader.GetInt32(0);
            DateTime receivedAt = ReadDateTime(reader, 1);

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

            int rssi = reader.IsDBNull(3) ? 0 : reader.GetInt32(3);
            byte[]? rawBytes = null;
            if (!reader.IsDBNull(4))
            {
                object rawVal = reader.GetValue(4);
                if (rawVal is byte[] blob)
                    rawBytes = blob;
                else if (rawVal is string rawHex)
                    rawBytes = ResolvePayloadBytes(null, rawHex);
            }
            string? manufacturerHex = reader.IsDBNull(5) ? null : reader.GetString(5);
            byte[] advertisementData = ResolvePayloadBytes(rawBytes, manufacturerHex);

            results.Add(new BleAdvertisementProjection(id, receivedAt, deviceAddress, rssi, advertisementData));
        }

        return results;
    }

    private static bool CanFallbackToPipe(ICoreServiceClient? client) => client is { IsConnected: true };

    private static bool IsDirectReadFallbackException(Exception ex) =>
        ex is SqliteException or IOException or UnauthorizedAccessException;

    private async Task<List<BleAdvertisementProjection>> QueryViaPipeAsync(
        DateTime? startInclusive,
        DateTime? endExclusive,
        int? afterIdExclusive,
        int maxIdInclusive,
        CancellationToken cancellationToken)
    {
        int pageSize = _pipePageSize;
        const int maxPages = 250;

        DateTime? queryFrom = startInclusive;
        DateTime? queryTo = endExclusive;
        int? minIdExclusive = afterIdExclusive;
        int? pageAfterId = minIdExclusive;
        bool drainingSameTimestamp = false;
        DateTime sameTimestampTarget = default;
        var seenIds = new HashSet<int>();
        var results = new List<BleAdvertisementProjection>(1024);

        for (int page = 0; page < maxPages; page++)
        {
            if (queryTo.HasValue && queryFrom.HasValue && queryFrom.Value >= queryTo.Value)
                break;

            DateTime? effectiveTo = queryTo;
            if (drainingSameTimestamp)
            {
                DateTime nextTick = sameTimestampTarget.AddTicks(1);
                effectiveTo = queryTo.HasValue && nextTick > queryTo.Value
                    ? queryTo.Value
                    : nextTick;
            }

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
                if (drainingSameTimestamp)
                {
                    drainingSameTimestamp = false;
                    queryFrom = sameTimestampTarget.AddTicks(1);
                    pageAfterId = minIdExclusive;
                    continue;
                }
                break;
            }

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

            DateTime firstRawTs = batch[0].ReceivedAt;
            DateTime lastRawTs = batch[^1].ReceivedAt;
            int lastId = batch[^1].Id;

            if (drainingSameTimestamp)
            {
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
                queryFrom = lastRawTs;
                pageAfterId = minIdExclusive;
            }
            else
            {
                drainingSameTimestamp = true;
                sameTimestampTarget = lastRawTs;
                queryFrom = lastRawTs;
                pageAfterId = Math.Max(minIdExclusive ?? 0, lastId);
            }
        }

        results.Sort(static (a, b) =>
        {
            int cmp = a.ReceivedAt.CompareTo(b.ReceivedAt);
            return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
        });

        return results;
    }

    private static DateTime ReadDateTime(SqliteDataReader reader, int ordinal)
    {
        if (reader.GetFieldType(ordinal) == typeof(string))
        {
            string raw = reader.GetString(ordinal);
            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime parsed))
                return parsed;
            if (DateTime.TryParse(raw, CultureInfo.CurrentCulture, DateTimeStyles.None, out DateTime currentParsed))
                return currentParsed;
        }

        return reader.GetDateTime(ordinal);
    }

    private static byte[] ResolvePayloadBytes(byte[]? rawBytes, string? manufacturerDataHex)
    {
        if (rawBytes is { Length: > 0 })
            return rawBytes;

        if (string.IsNullOrWhiteSpace(manufacturerDataHex))
            return Array.Empty<byte>();

        string cleaned = manufacturerDataHex.Replace("-", string.Empty).Replace(" ", string.Empty).Trim();
        if (cleaned.Length == 0 || cleaned.Length % 2 != 0)
            return Array.Empty<byte>();

        try
        {
            return Convert.FromHexString(cleaned);
        }
        catch (FormatException)
        {
            return Array.Empty<byte>();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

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
