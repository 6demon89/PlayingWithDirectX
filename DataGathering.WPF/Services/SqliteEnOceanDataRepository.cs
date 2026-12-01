// =============================================================================
// File: SqliteEnOceanDataRepository.cs
// Layer: WPF Services (SQLite EnOcean Telemetry & Sender Config Repository)
// Purpose:
//   Implements IEnOceanDataRepository against two SQLite databases:
//   1. Telemetry DB (read-only): queries raw UART byte chunks recorded by the
//      background service from FTDI EnOcean dongles (`UartDatas` + `FTDIDevices`).
//   2. Config DB (read/write): persists user-assigned sender aliases, EEP
//      profile overrides, and chart selection checkboxes (`EnOceanSenderConfigs`),
//      enforcing 1-to-1 alias uniqueness via SQLite UNIQUE partial indexes.
// =============================================================================

using System.Globalization;
using System.IO;
using DataGathering.DataContext;
using DataGathering.WPF.Models;
using Microsoft.Data.Sqlite;

namespace DataGathering.WPF.Services;

/// <summary>
/// SQLite implementation of <see cref="IEnOceanDataRepository"/> separating read-only telemetry queries
/// from read-write per-user sender configuration storage.
/// </summary>
public sealed class SqliteEnOceanDataRepository : IEnOceanDataRepository
{
    /// <summary>Path to the shared telemetry SQLite database (<c>products.db</c>).</summary>
    private readonly string _telemetryDatabasePath;

    /// <summary>Standard read-only connection string for querying <c>UartDatas</c>.</summary>
    private readonly string _telemetryConnectionString;

    /// <summary>Fallback <c>immutable=1</c> read-only connection string if the telemetry DB is locked.</summary>
    private readonly string _immutableTelemetryConnectionString;

    /// <summary>Path to the writable sender configuration SQLite database (<c>enocean-config.db</c>).</summary>
    private readonly string _configDatabasePath;

    /// <summary>Writable connection string for <c>EnOceanSenderConfigs</c>.</summary>
    private readonly string _configConnectionString;

    /// <summary>Async semaphore serializing repository operations across background tasks.</summary>
    private readonly SemaphoreSlim _dbLock = new(1, 1);

    /// <summary>Atomic flag (<c>0</c> or <c>1</c>) indicating whether the config DB schema has been initialized.</summary>
    private int _configSchemaEnsured;

    /// <summary>Atomic disposal flag (<c>0</c> = active, <c>1</c> = disposed).</summary>
    private int _disposed;

    /// <summary>Gets the file path to the primary SQLite telemetry database.</summary>
    public string DatabasePath => _telemetryDatabasePath;

    /// <summary>Gets the file path to the writable EnOcean sender configuration database.</summary>
    public string ConfigDatabasePath => _configDatabasePath;

    /// <summary>
    /// Initializes a new <see cref="SqliteEnOceanDataRepository"/> with optional custom telemetry and config database paths.
    /// </summary>
    /// <param name="databasePath">
    /// Optional custom telemetry SQLite file path. When <c>null</c>, defaults to <c>%ProgramData%\DataGathering\products.db</c>.
    /// </param>
    /// <param name="configDatabasePath">
    /// Optional custom config SQLite file path. When <c>null</c>, defaults to <c>%LocalAppData%\DataGathering\enocean-config.db</c>
    /// (or shares <paramref name="databasePath"/> if an explicit test database path was provided).
    /// </param>
    public SqliteEnOceanDataRepository(string? databasePath = null, string? configDatabasePath = null)
    {
        if (!string.IsNullOrWhiteSpace(databasePath))
        {
            // Explicit telemetry path (commonly used in tests): reuse the same DB for config unless overridden.
            _telemetryDatabasePath = databasePath;
            _configDatabasePath = !string.IsNullOrWhiteSpace(configDatabasePath)
                ? configDatabasePath
                : databasePath;
        }
        else
        {
            // Production default: telemetry lives in ProgramData (written by Windows Service),
            // while user-specific UI config lives in LocalApplicationData so non-admin users can always save aliases.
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

    /// <summary>
    /// Builds a URI connection string with <c>immutable=1</c> for lock-free fallback reads on the telemetry DB.
    /// </summary>
    /// <param name="databasePath">Path to the SQLite database file.</param>
    /// <returns>An immutable read-only SQLite connection string.</returns>
    private static string BuildImmutableReadOnlyConnectionString(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            return string.Empty;

        try
        {
            // Convert filesystem path to file:// URI required by SQLite's immutable=1 query parameter.
            string fullPath = Path.GetFullPath(databasePath);
            string fileUri = new Uri(fullPath).AbsoluteUri;
            return $"Data Source={fileUri}?immutable=1;Mode=ReadOnly;Default Timeout=5;Pooling=False";
        }
        catch
        {
            return $"Data Source={databasePath};Mode=ReadOnly;Default Timeout=5;Pooling=False";
        }
    }

    /// <summary>
    /// Ensures the <c>EnOceanSenderConfigs</c> table and unique indexes exist, and migrates any legacy configs
    /// from the ProgramData database on first run.
    /// </summary>
    private void EnsureConfigSchemaInitialized()
    {
        // Fast-path skip once initialized.
        if (Volatile.Read(ref _configSchemaEnsured) != 0)
            return;

        // Ensure the parent folder for the config database exists.
        string? directory = Path.GetDirectoryName(_configDatabasePath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            Directory.CreateDirectory(directory);

        // If config and telemetry share a single DB file (e.g., in tests), let EF Core DataStorage create the schema.
        if (string.Equals(_configDatabasePath, _telemetryDatabasePath, StringComparison.OrdinalIgnoreCase))
        {
            using var storage = new DataStorage(_configDatabasePath);
            Volatile.Write(ref _configSchemaEnsured, 1);
            return;
        }

        // Otherwise create the standalone config table and unique indexes using raw DDL SQL.
        using (var connection = new SqliteConnection(_configConnectionString))
        {
            connection.Open();
            using (var cmd = connection.CreateCommand())
            {
                // Multi-line C# raw string literal (""" ... """) enables WAL mode, creates the table,
                // and enforces case-insensitive uniqueness on SenderId and non-empty Alias values.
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

            // If the new per-user config table is empty and a legacy ProgramData DB exists, migrate old aliases once.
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

    /// <summary>
    /// Best-effort one-time copy of legacy <c>EnOceanSenderConfigs</c> rows from the shared ProgramData DB
    /// into the per-user <c>enocean-config.db</c>.
    /// </summary>
    /// <param name="targetConfigConnection">Already-open writable connection to the target config database.</param>
    private void TryMigrateLegacySenderConfigs(SqliteConnection targetConfigConnection)
    {
        try
        {
            using var legacyConn = new SqliteConnection(_telemetryConnectionString);
            legacyConn.Open();

            // Check SQLite's sqlite_master catalog to see if the legacy table even exists.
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

            // Wrap all migrated inserts in a single SQLite transaction for speed and atomicity.
            using var tx = targetConfigConnection.BeginTransaction();
            using var insertCmd = targetConfigConnection.CreateCommand();
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT OR IGNORE INTO EnOceanSenderConfigs
                    (SenderId, Alias, EepProfileId, IsSelected, Notes, CreatedAtUtc, UpdatedAtUtc)
                VALUES
                    (@senderId, @alias, @eep, @selected, @notes, @created, @updated);
                """;

            // Pre-create reusable parameterized SqliteParameter objects to update values inside the loop cleanly.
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
                // Normalize sender ID and skip invalid/blank rows.
                string senderId = EnOceanIdNormalizer.Normalize(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
                if (string.IsNullOrEmpty(senderId))
                    continue;

                string? alias = reader.IsDBNull(1) ? null : EnOceanIdNormalizer.NormalizeAlias(reader.GetString(1));
                string? eep = reader.IsDBNull(2) ? null : reader.GetString(2);
                int isSelected = reader.IsDBNull(3) || reader.GetInt32(3) != 0 ? 1 : 0;
                string? notes = reader.IsDBNull(4) ? null : reader.GetString(4);
                string created = reader.IsDBNull(5) ? nowIso : reader.GetString(5);
                string updated = reader.IsDBNull(6) ? nowIso : reader.GetString(6);

                // DBNull.Value represents SQL NULL for nullable columns.
                pSender.Value = senderId;
                pAlias.Value = (object?)alias ?? DBNull.Value;
                pEep.Value = (object?)eep ?? DBNull.Value;
                pSelected.Value = isSelected;
                pNotes.Value = (object?)notes ?? DBNull.Value;
                pCreated.Value = created;
                pUpdated.Value = updated;
                insertCmd.ExecuteNonQuery();
            }

            // Commit the migration transaction.
            tx.Commit();
        }
        catch
        {
            // Best-effort migration from legacy ProgramData DB; ignore if unreadable or absent.
        }
    }

    /// <summary>
    /// Opens the writable config database connection after ensuring schema initialization.
    /// </summary>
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

    /// <summary>
    /// Opens a standard read-only connection to the EnOcean telemetry database.
    /// </summary>
    private async Task<SqliteConnection> OpenTelemetryConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_telemetryConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-16384;";
        await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>
    /// Opens an <c>immutable=1</c> snapshot connection to the telemetry database when standard read-only fails.
    /// </summary>
    private async Task<SqliteConnection> OpenImmutableTelemetryConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_immutableTelemetryConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA temp_store=MEMORY; PRAGMA cache_size=-16384;";
        await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>
    /// Loads all saved EnOcean sender configuration records ordered by insertion ID.
    /// </summary>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>List of <see cref="EnOceanSenderConfigRecord"/> items.</returns>
    public async Task<IReadOnlyList<EnOceanSenderConfigRecord>> GetAllSenderConfigsAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // Lock repository access to prevent concurrent connection/migration races.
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
            // Stream each config row from SQLite into an immutable EnOceanSenderConfigRecord.
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string senderId = EnOceanIdNormalizer.Normalize(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
                if (string.IsNullOrEmpty(senderId))
                    continue;

                string? alias = reader.IsDBNull(1) ? null : EnOceanIdNormalizer.NormalizeAlias(reader.GetString(1));
                string? eep = reader.IsDBNull(2) ? null : reader.GetString(2);
                // Default IsSelected to true if null; otherwise non-zero integer means selected.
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

    /// <summary>
    /// Inserts or updates a sender configuration inside a transaction while validating 1-to-1 alias uniqueness.
    /// </summary>
    /// <param name="config">Sender configuration values to persist.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>A <see cref="SenderAliasSaveResult"/> reporting success or an alias conflict message.</returns>
    public async Task<SenderAliasSaveResult> UpsertSenderConfigAsync(
        EnOceanSenderConfigRecord config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // Normalize sender ID, alias, EEP profile ID, and notes before opening the transaction.
        string normalizedSenderId = EnOceanIdNormalizer.Normalize(config.SenderId);
        if (string.IsNullOrEmpty(normalizedSenderId))
            return new SenderAliasSaveResult(false, "Sender ID cannot be empty.");

        string? normalizedAlias = EnOceanIdNormalizer.NormalizeAlias(config.Alias);
        string? normalizedEep = string.IsNullOrWhiteSpace(config.EepProfileId)
            ? null
            : config.EepProfileId.Trim().ToUpperInvariant();
        string? normalizedNotes = string.IsNullOrWhiteSpace(config.Notes) ? null : config.Notes.Trim();
        // Round-trip ISO-8601 UTC timestamp format ("O").
        string nowIso = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            await using var connection = await OpenConfigConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            // Step 1: If a non-empty alias was supplied, verify no OTHER sender already owns that alias (1-to-1 rule).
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
                    // Conflict found: roll back transaction and return a user-friendly error naming the conflicting sender.
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    string conflictNormalized = EnOceanIdNormalizer.Normalize(conflictSender);
                    return new SenderAliasSaveResult(
                        false,
                        $"Alias '{normalizedAlias}' is already assigned to sender {conflictNormalized}. Aliases must be unique 1-to-1.",
                        conflictNormalized);
                }
            }

            // Step 2: Check whether a config row already exists for this SenderId.
            await using var findCmd = connection.CreateCommand();
            findCmd.Transaction = tx;
            findCmd.CommandText = "SELECT Id FROM EnOceanSenderConfigs WHERE LOWER(SenderId) = LOWER(@senderId) LIMIT 1;";
            findCmd.Parameters.AddWithValue("@senderId", normalizedSenderId);
            object? existingIdObj = await findCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

            if (existingIdObj is not null and not DBNull)
            {
                // Existing row found: update all mutable fields in place.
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
                // No existing row for this SenderId: insert a brand-new configuration record.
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

            // Commit the insert/update transaction to disk.
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SenderAliasSaveResult(true);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            // SQLite error code 19 = SQLITE_CONSTRAINT (e.g., race condition hit the UNIQUE Alias index).
            return new SenderAliasSaveResult(
                false,
                $"Alias '{normalizedAlias}' is already assigned to another sender (1-to-1 constraint).");
        }
        finally
        {
            _dbLock.Release();
        }
    }

    /// <summary>
    /// Updates the selection checkbox state for a single EnOcean sender by delegating to <see cref="UpdateSenderSelectionsBatchAsync"/>.
    /// </summary>
    /// <param name="senderId">8-hex-digit EnOcean sender ID.</param>
    /// <param name="isSelected">Whether the sender is selected for display.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous update.</returns>
    public Task UpdateSenderSelectionAsync(
        string senderId,
        bool isSelected,
        CancellationToken cancellationToken = default)
    {
        // Normalize the sender ID and skip blank IDs safely.
        string normalized = EnOceanIdNormalizer.Normalize(senderId);
        if (string.IsNullOrEmpty(normalized))
            return Task.CompletedTask;

        // Reuse the batch implementation with a single-entry dictionary.
        return UpdateSenderSelectionsBatchAsync(
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { [normalized] = isSelected },
            cancellationToken);
    }

    /// <summary>
    /// Saves multiple sender selection flags in a single atomic SQLite transaction (creating minimal rows for newly seen senders).
    /// </summary>
    /// <param name="selections">Dictionary mapping sender IDs to their desired selection states.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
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

            // Deconstruct each KeyValuePair into (rawId, isSelected) inside a single transaction.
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
                    // Update only IsSelected and UpdatedAtUtc so existing Alias/EEP/Notes stay untouched.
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
                    // Sender had no config row yet: insert one with null Alias/EEP/Notes and the chosen IsSelected flag.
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

            // Commit all selection updates together.
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    /// <summary>
    /// Queries raw UART chunks from SQLite (<c>UartDatas</c>) in chronological order, falling back to
    /// <c>immutable=1</c> mode if locked and returning an empty list if the database or table does not yet exist.
    /// </summary>
    /// <param name="startUtcInclusive">Optional inclusive UTC start timestamp.</param>
    /// <param name="endUtcExclusive">Optional exclusive UTC end timestamp.</param>
    /// <param name="maxRows">Row cap (clamped between 1 and 200,000).</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>Chronologically ordered <see cref="StoredUartChunk"/> items.</returns>
    public async Task<IReadOnlyList<StoredUartChunk>> GetStoredUartChunksAsync(
        DateTime? startUtcInclusive,
        DateTime? endUtcExclusive,
        int maxRows = 50_000,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        // If the shared telemetry DB hasn't been created yet, return an empty array immediately.
        if (!File.Exists(_telemetryDatabasePath))
            return Array.Empty<StoredUartChunk>();

        // Clamp the limit so callers cannot accidentally request unbounded rows into memory.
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
                // SQLite error code 1 = SQLITE_ERROR (typically missing UartDatas table on a fresh DB): treat as empty.
                return Array.Empty<StoredUartChunk>();
            }
            catch (SqliteException) when (File.Exists(_telemetryDatabasePath))
            {
                // Locking/permission failure on standard read-only connection: retry using immutable=1 snapshot mode.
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

    /// <summary>
    /// Executes the <c>UartDatas</c> LEFT JOIN <c>FTDIDevices</c> SQL query and returns chunks in chronological order.
    /// </summary>
    private static async Task<List<StoredUartChunk>> QueryStoredUartChunksAsync(
        SqliteConnection connection,
        DateTime? startUtcInclusive,
        DateTime? endUtcExclusive,
        int clampedLimit,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();

        // Query the newest rows first (ORDER BY DESC LIMIT @limit) so capped queries always keep the most recent history.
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
        // Intern FTDI dongle serial strings to avoid allocating duplicate strings for thousands of chunks.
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

    /// <summary>
    /// Reads a SQLite timestamp column and normalizes its <see cref="DateTimeKind"/> to <see cref="DateTimeKind.Utc"/>.
    /// </summary>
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

        // Ensure unspecified SQLite timestamps are treated as UTC rather than silently assuming local time.
        return dt.Kind switch
        {
            DateTimeKind.Utc => dt,
            DateTimeKind.Local => dt.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
        };
    }

    /// <summary>
    /// Releases the internal semaphore lock cleanly once any active query completes.
    /// </summary>
    public void Dispose()
    {
        // Idempotent atomic check so calling Dispose() multiple times is safe.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        // Wait for any active database call to finish before disposing the SemaphoreSlim.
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

