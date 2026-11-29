using System.Globalization;
using System.IO;
using DataGathering.DataContext;
using DataGathering.WPF.Models;
using Microsoft.Data.Sqlite;

namespace DataGathering.WPF.Services;

public sealed class SqliteEnOceanDataRepository : IEnOceanDataRepository
{
    private readonly string _telemetryDatabasePath;
    private readonly string _telemetryConnectionString;
    private readonly string _immutableTelemetryConnectionString;
    private readonly string _configDatabasePath;
    private readonly string _configConnectionString;
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private int _configSchemaEnsured;
    private int _disposed;

    public string DatabasePath => _telemetryDatabasePath;
    public string ConfigDatabasePath => _configDatabasePath;

    public SqliteEnOceanDataRepository(string? databasePath = null, string? configDatabasePath = null)
    {
        if (!string.IsNullOrWhiteSpace(databasePath))
        {
            _telemetryDatabasePath = databasePath;
            _configDatabasePath = !string.IsNullOrWhiteSpace(configDatabasePath)
                ? configDatabasePath
                : databasePath;
        }
        else
        {
            string commonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            _telemetryDatabasePath = Path.Combine(commonData, "DataGathering", "products.db");

            _configDatabasePath = !string.IsNullOrWhiteSpace(configDatabasePath)
                ? configDatabasePath
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DataGathering",
                    "enocean-config.db");
        }

        _telemetryConnectionString = $"Data Source={_telemetryDatabasePath};Mode=ReadOnly;Default Timeout=5;Pooling=True";
        _immutableTelemetryConnectionString = BuildImmutableReadOnlyConnectionString(_telemetryDatabasePath);
        _configConnectionString = $"Data Source={_configDatabasePath};Default Timeout=5;Pooling=True";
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

    private void EnsureConfigSchemaInitialized()
    {
        if (Volatile.Read(ref _configSchemaEnsured) != 0)
            return;

        string? directory = Path.GetDirectoryName(_configDatabasePath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            Directory.CreateDirectory(directory);

        if (string.Equals(_configDatabasePath, _telemetryDatabasePath, StringComparison.OrdinalIgnoreCase))
        {
            using var storage = new DataStorage(_configDatabasePath);
            Volatile.Write(ref _configSchemaEnsured, 1);
            return;
        }

        using (var connection = new SqliteConnection(_configConnectionString))
        {
            connection.Open();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = """
                    PRAGMA journal_mode=WAL;
                    PRAGMA synchronous=NORMAL;
                    PRAGMA busy_timeout=5000;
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

            if (File.Exists(_telemetryDatabasePath))
            {
                using var countCmd = connection.CreateCommand();
                countCmd.CommandText = "SELECT COUNT(1) FROM EnOceanSenderConfigs;";
                long existingCount = Convert.ToInt64(countCmd.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
                if (existingCount == 0)
                    TryMigrateLegacySenderConfigs(connection);
            }
        }

        Volatile.Write(ref _configSchemaEnsured, 1);
    }

    private void TryMigrateLegacySenderConfigs(SqliteConnection targetConfigConnection)
    {
        try
        {
            using var legacyConn = new SqliteConnection(_telemetryConnectionString);
            legacyConn.Open();

            using var existsCmd = legacyConn.CreateCommand();
            existsCmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='EnOceanSenderConfigs' LIMIT 1;";
            if (existsCmd.ExecuteScalar() is null)
                return;

            using var readCmd = legacyConn.CreateCommand();
            readCmd.CommandText = """
                SELECT SenderId, Alias, EepProfileId, IsSelected, Notes, CreatedAtUtc, UpdatedAtUtc
                FROM EnOceanSenderConfigs
                ORDER BY Id ASC;
                """;

            using var tx = targetConfigConnection.BeginTransaction();
            using var insertCmd = targetConfigConnection.CreateCommand();
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT OR IGNORE INTO EnOceanSenderConfigs
                    (SenderId, Alias, EepProfileId, IsSelected, Notes, CreatedAtUtc, UpdatedAtUtc)
                VALUES
                    (@senderId, @alias, @eep, @selected, @notes, @created, @updated);
                """;

            var pSender = insertCmd.Parameters.Add("@senderId", SqliteType.Text);
            var pAlias = insertCmd.Parameters.Add("@alias", SqliteType.Text);
            var pEep = insertCmd.Parameters.Add("@eep", SqliteType.Text);
            var pSelected = insertCmd.Parameters.Add("@selected", SqliteType.Integer);
            var pNotes = insertCmd.Parameters.Add("@notes", SqliteType.Text);
            var pCreated = insertCmd.Parameters.Add("@created", SqliteType.Text);
            var pUpdated = insertCmd.Parameters.Add("@updated", SqliteType.Text);

            string nowIso = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            using var reader = readCmd.ExecuteReader();
            while (reader.Read())
            {
                string senderId = EnOceanIdNormalizer.Normalize(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
                if (string.IsNullOrEmpty(senderId))
                    continue;

                string? alias = reader.IsDBNull(1) ? null : EnOceanIdNormalizer.NormalizeAlias(reader.GetString(1));
                string? eep = reader.IsDBNull(2) ? null : reader.GetString(2);
                int isSelected = reader.IsDBNull(3) || reader.GetInt32(3) != 0 ? 1 : 0;
                string? notes = reader.IsDBNull(4) ? null : reader.GetString(4);
                string created = reader.IsDBNull(5) ? nowIso : reader.GetString(5);
                string updated = reader.IsDBNull(6) ? nowIso : reader.GetString(6);

                pSender.Value = senderId;
                pAlias.Value = (object?)alias ?? DBNull.Value;
                pEep.Value = (object?)eep ?? DBNull.Value;
                pSelected.Value = isSelected;
                pNotes.Value = (object?)notes ?? DBNull.Value;
                pCreated.Value = created;
                pUpdated.Value = updated;
                insertCmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
        catch
        {
            // Best-effort migration from legacy ProgramData DB; ignore if unreadable or absent.
        }
    }

    private async Task<SqliteConnection> OpenConfigConnectionAsync(CancellationToken cancellationToken)
    {
        EnsureConfigSchemaInitialized();
        var connection = new SqliteConnection(_configConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-16384;";
        await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private async Task<SqliteConnection> OpenTelemetryConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_telemetryConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-16384;";
        await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private async Task<SqliteConnection> OpenImmutableTelemetryConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_immutableTelemetryConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA temp_store=MEMORY; PRAGMA cache_size=-16384;";
        await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    public async Task<IReadOnlyList<EnOceanSenderConfigRecord>> GetAllSenderConfigsAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            await using var connection = await OpenConfigConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT SenderId, Alias, EepProfileId, IsSelected, Notes, UpdatedAtUtc
                FROM EnOceanSenderConfigs
                ORDER BY Id ASC;
                """;

            var results = new List<EnOceanSenderConfigRecord>();
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string senderId = EnOceanIdNormalizer.Normalize(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
                if (string.IsNullOrEmpty(senderId))
                    continue;

                string? alias = reader.IsDBNull(1) ? null : EnOceanIdNormalizer.NormalizeAlias(reader.GetString(1));
                string? eep = reader.IsDBNull(2) ? null : reader.GetString(2);
                bool isSelected = reader.IsDBNull(3) || reader.GetInt32(3) != 0;
                string? notes = reader.IsDBNull(4) ? null : reader.GetString(4);
                DateTime updatedAtUtc = reader.IsDBNull(5) ? DateTime.UtcNow : ReadUtcDateTime(reader, 5);

                results.Add(new EnOceanSenderConfigRecord(senderId, alias, eep, isSelected, notes, updatedAtUtc));
            }

            return results;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<SenderAliasSaveResult> UpsertSenderConfigAsync(
        EnOceanSenderConfigRecord config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        string normalizedSenderId = EnOceanIdNormalizer.Normalize(config.SenderId);
        if (string.IsNullOrEmpty(normalizedSenderId))
            return new SenderAliasSaveResult(false, "Sender ID cannot be empty.");

        string? normalizedAlias = EnOceanIdNormalizer.NormalizeAlias(config.Alias);
        string? normalizedEep = string.IsNullOrWhiteSpace(config.EepProfileId)
            ? null
            : config.EepProfileId.Trim().ToUpperInvariant();
        string? normalizedNotes = string.IsNullOrWhiteSpace(config.Notes) ? null : config.Notes.Trim();
        string nowIso = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            await using var connection = await OpenConfigConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(normalizedAlias))
            {
                await using var conflictCmd = connection.CreateCommand();
                conflictCmd.Transaction = tx;
                conflictCmd.CommandText = """
                    SELECT SenderId
                    FROM EnOceanSenderConfigs
                    WHERE Alias IS NOT NULL
                      AND LOWER(TRIM(Alias)) = LOWER(@alias)
                      AND LOWER(SenderId) <> LOWER(@senderId)
                    LIMIT 1;
                    """;
                conflictCmd.Parameters.AddWithValue("@alias", normalizedAlias);
                conflictCmd.Parameters.AddWithValue("@senderId", normalizedSenderId);

                object? conflictObj = await conflictCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (conflictObj is string conflictSender && !string.IsNullOrWhiteSpace(conflictSender))
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    string conflictNormalized = EnOceanIdNormalizer.Normalize(conflictSender);
                    return new SenderAliasSaveResult(
                        false,
                        $"Alias '{normalizedAlias}' is already assigned to sender {conflictNormalized}. Aliases must be unique 1-to-1.",
                        conflictNormalized);
                }
            }

            await using var findCmd = connection.CreateCommand();
            findCmd.Transaction = tx;
            findCmd.CommandText = "SELECT Id FROM EnOceanSenderConfigs WHERE LOWER(SenderId) = LOWER(@senderId) LIMIT 1;";
            findCmd.Parameters.AddWithValue("@senderId", normalizedSenderId);
            object? existingIdObj = await findCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

            if (existingIdObj is not null and not DBNull)
            {
                await using var updateCmd = connection.CreateCommand();
                updateCmd.Transaction = tx;
                updateCmd.CommandText = """
                    UPDATE EnOceanSenderConfigs
                    SET SenderId = @senderId,
                        Alias = @alias,
                        EepProfileId = @eep,
                        IsSelected = @selected,
                        Notes = @notes,
                        UpdatedAtUtc = @updated
                    WHERE Id = @id;
                    """;
                updateCmd.Parameters.AddWithValue("@senderId", normalizedSenderId);
                updateCmd.Parameters.AddWithValue("@alias", (object?)normalizedAlias ?? DBNull.Value);
                updateCmd.Parameters.AddWithValue("@eep", (object?)normalizedEep ?? DBNull.Value);
                updateCmd.Parameters.AddWithValue("@selected", config.IsSelected ? 1 : 0);
                updateCmd.Parameters.AddWithValue("@notes", (object?)normalizedNotes ?? DBNull.Value);
                updateCmd.Parameters.AddWithValue("@updated", nowIso);
                updateCmd.Parameters.AddWithValue("@id", Convert.ToInt32(existingIdObj, CultureInfo.InvariantCulture));
                await updateCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var insertCmd = connection.CreateCommand();
                insertCmd.Transaction = tx;
                insertCmd.CommandText = """
                    INSERT INTO EnOceanSenderConfigs
                        (SenderId, Alias, EepProfileId, IsSelected, Notes, CreatedAtUtc, UpdatedAtUtc)
                    VALUES
                        (@senderId, @alias, @eep, @selected, @notes, @created, @updated);
                    """;
                insertCmd.Parameters.AddWithValue("@senderId", normalizedSenderId);
                insertCmd.Parameters.AddWithValue("@alias", (object?)normalizedAlias ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@eep", (object?)normalizedEep ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@selected", config.IsSelected ? 1 : 0);
                insertCmd.Parameters.AddWithValue("@notes", (object?)normalizedNotes ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@created", nowIso);
                insertCmd.Parameters.AddWithValue("@updated", nowIso);
                await insertCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SenderAliasSaveResult(true);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return new SenderAliasSaveResult(
                false,
                $"Alias '{normalizedAlias}' is already assigned to another sender (1-to-1 constraint).");
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public Task UpdateSenderSelectionAsync(
        string senderId,
        bool isSelected,
        CancellationToken cancellationToken = default)
    {
        string normalized = EnOceanIdNormalizer.Normalize(senderId);
        if (string.IsNullOrEmpty(normalized))
            return Task.CompletedTask;

        return UpdateSenderSelectionsBatchAsync(
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { [normalized] = isSelected },
            cancellationToken);
    }

    public async Task UpdateSenderSelectionsBatchAsync(
        IReadOnlyDictionary<string, bool> selections,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selections);
        if (selections.Count == 0)
            return;

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        string nowIso = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            await using var connection = await OpenConfigConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            foreach (var (rawId, isSelected) in selections)
            {
                string senderId = EnOceanIdNormalizer.Normalize(rawId);
                if (string.IsNullOrEmpty(senderId))
                    continue;

                await using var findCmd = connection.CreateCommand();
                findCmd.Transaction = tx;
                findCmd.CommandText = "SELECT Id FROM EnOceanSenderConfigs WHERE LOWER(SenderId) = LOWER(@senderId) LIMIT 1;";
                findCmd.Parameters.AddWithValue("@senderId", senderId);
                object? existingIdObj = await findCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

                if (existingIdObj is not null and not DBNull)
                {
                    await using var updateCmd = connection.CreateCommand();
                    updateCmd.Transaction = tx;
                    updateCmd.CommandText = """
                        UPDATE EnOceanSenderConfigs
                        SET IsSelected = @selected, UpdatedAtUtc = @updated
                        WHERE Id = @id;
                        """;
                    updateCmd.Parameters.AddWithValue("@selected", isSelected ? 1 : 0);
                    updateCmd.Parameters.AddWithValue("@updated", nowIso);
                    updateCmd.Parameters.AddWithValue("@id", Convert.ToInt32(existingIdObj, CultureInfo.InvariantCulture));
                    await updateCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await using var insertCmd = connection.CreateCommand();
                    insertCmd.Transaction = tx;
                    insertCmd.CommandText = """
                        INSERT INTO EnOceanSenderConfigs
                            (SenderId, Alias, EepProfileId, IsSelected, Notes, CreatedAtUtc, UpdatedAtUtc)
                        VALUES
                            (@senderId, NULL, NULL, @selected, NULL, @created, @updated);
                        """;
                    insertCmd.Parameters.AddWithValue("@senderId", senderId);
                    insertCmd.Parameters.AddWithValue("@selected", isSelected ? 1 : 0);
                    insertCmd.Parameters.AddWithValue("@created", nowIso);
                    insertCmd.Parameters.AddWithValue("@updated", nowIso);
                    await insertCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<IReadOnlyList<StoredUartChunk>> GetStoredUartChunksAsync(
        DateTime? startUtcInclusive,
        DateTime? endUtcExclusive,
        int maxRows = 50_000,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!File.Exists(_telemetryDatabasePath))
            return Array.Empty<StoredUartChunk>();

        int clampedLimit = Math.Clamp(maxRows, 1, 200_000);

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            try
            {
                await using var connection = await OpenTelemetryConnectionAsync(cancellationToken).ConfigureAwait(false);
                return await QueryStoredUartChunksAsync(
                    connection, startUtcInclusive, endUtcExclusive, clampedLimit, cancellationToken).ConfigureAwait(false);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
            {
                return Array.Empty<StoredUartChunk>();
            }
            catch (SqliteException) when (File.Exists(_telemetryDatabasePath))
            {
                try
                {
                    await using var immutableConn = await OpenImmutableTelemetryConnectionAsync(cancellationToken).ConfigureAwait(false);
                    return await QueryStoredUartChunksAsync(
                        immutableConn, startUtcInclusive, endUtcExclusive, clampedLimit, cancellationToken).ConfigureAwait(false);
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
                {
                    return Array.Empty<StoredUartChunk>();
                }
            }
        }
        finally
        {
            _dbLock.Release();
        }
    }

    private static async Task<List<StoredUartChunk>> QueryStoredUartChunksAsync(
        SqliteConnection connection,
        DateTime? startUtcInclusive,
        DateTime? endUtcExclusive,
        int clampedLimit,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();

        var sql = new System.Text.StringBuilder("""
            SELECT u.Id, COALESCE(f.SerialNumber, ''), u.RawData, u.RecievedAt
            FROM UartDatas u
            LEFT JOIN FTDIDevices f ON u.FTDIDeviceId = f.Id
            WHERE u.RawData IS NOT NULL
            """);

        if (startUtcInclusive.HasValue)
        {
            sql.Append(" AND u.RecievedAt >= @start");
            cmd.Parameters.AddWithValue("@start", startUtcInclusive.Value.ToUniversalTime());
        }

        if (endUtcExclusive.HasValue)
        {
            sql.Append(" AND u.RecievedAt < @end");
            cmd.Parameters.AddWithValue("@end", endUtcExclusive.Value.ToUniversalTime());
        }

        sql.Append(" ORDER BY u.RecievedAt DESC, u.Id DESC LIMIT @limit;");
        cmd.Parameters.AddWithValue("@limit", clampedLimit);
        cmd.CommandText = sql.ToString();

        var results = new List<StoredUartChunk>(1024);
        var serialPool = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            int id = reader.GetInt32(0);
            string rawSerial = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
            if (!serialPool.TryGetValue(rawSerial, out string? serial))
            {
                serialPool.Add(rawSerial);
                serial = rawSerial;
            }

            byte[] rawData = reader.IsDBNull(2) ? Array.Empty<byte>() : (byte[])reader.GetValue(2);
            if (rawData.Length == 0)
                continue;

            DateTime receivedAtUtc = ReadUtcDateTime(reader, 3);
            results.Add(new StoredUartChunk(id, serial, rawData, receivedAtUtc));
        }

        // Reverse so chunks are returned in chronological order for ESP3 stream parsing
        results.Reverse();
        return results;
    }

    private static DateTime ReadUtcDateTime(SqliteDataReader reader, int ordinal)
    {
        DateTime dt;
        if (reader.GetFieldType(ordinal) == typeof(string))
        {
            string raw = reader.GetString(ordinal);
            if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt) &&
                !DateTime.TryParse(raw, CultureInfo.CurrentCulture, DateTimeStyles.None, out dt))
            {
                dt = reader.GetDateTime(ordinal);
            }
        }
        else
        {
            dt = reader.GetDateTime(ordinal);
        }

        return dt.Kind switch
        {
            DateTimeKind.Utc => dt,
            DateTimeKind.Local => dt.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
        };
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _dbLock.Wait();
        try
        {
        }
        finally
        {
            _dbLock.Release();
            _dbLock.Dispose();
        }
    }
}

