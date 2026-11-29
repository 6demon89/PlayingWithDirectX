// ============================================================================
// File: HttpSyncServer.cs
// Purpose: Implements a lightweight, embedded HTTP/1.1 sync server (using raw
//          TCP sockets) plus a UDP LAN discovery beacon so Android phones on
//          the same Wi-Fi network can find this PC and upload BLE packets.
// Solution Role: Runs inside CoreService / DataGathering to receive JSON batches
//                of BLE advertisements from Android companion apps at POST
//                /api/sync, deduplicate them against SQLite via DataStorage,
//                save new rows, and raise events for live UI/telemetry updates.
// ============================================================================

using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DataGathering.DataContext;

/// <summary>
/// Represents the outcome of processing one Android JSON sync payload.
/// A <c>record</c> is a compact, immutable C# reference type ideal for returning structured results;
/// <c>sealed</c> prevents other classes from inheriting from it.
/// </summary>
/// <param name="IsValid"><c>true</c> if the JSON payload was a valid array; otherwise <c>false</c>.</param>
/// <param name="VerifiedIds">IDs of records that are confirmed stored (newly inserted or already present as duplicates) so the Android phone can safely mark them synced.</param>
/// <param name="InsertedCount">Number of genuinely new <c>BleAdvertisement</c> rows inserted into SQLite.</param>
/// <param name="Error">Optional human-readable error message when <c>IsValid</c> is <c>false</c>.</param>
public sealed record AndroidSyncResult(bool IsValid, IReadOnlyList<long> VerifiedIds, int InsertedCount, string? Error = null);

/// <summary>
/// Embedded TCP-based HTTP server and UDP discovery broadcaster that receives BLE advertisement
/// batches from Android devices and persists them to SQLite via <c>DataStorage</c>.
/// Implements <c>IDisposable</c> so network sockets, cancellation tokens, and locks are cleanly released on shutdown.
/// </summary>
public sealed class HttpSyncServer : IDisposable
{
    /// <summary>
    /// Default TCP port (5000) where the HTTP sync server listens for incoming Android POST requests.
    /// </summary>
    public const int DefaultHttpPort = 5000;

    /// <summary>
    /// Default UDP port (8888) where the server broadcasts discovery beacons on the local network.
    /// </summary>
    public const int DefaultDiscoveryPort = 8888;

    /// <summary>
    /// Backwards-compatible alias for <see cref="DefaultHttpPort"/>.
    /// </summary>
    public const int HttpPort = DefaultHttpPort;

    /// <summary>
    /// Backwards-compatible alias for <see cref="DefaultDiscoveryPort"/>.
    /// </summary>
    public const int DiscoveryPort = DefaultDiscoveryPort;

    /// <summary>
    /// Safety cap (16 MiB) on the maximum HTTP request body size accepted from a client, preventing memory exhaustion.
    /// </summary>
    public const int MaxRequestBodyBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Safety cap (64 KiB) on the maximum HTTP header block size before rejecting or closing a malformed request.
    /// </summary>
    private const int MaxHeaderBytes = 64 * 1024;

    /// <summary>
    /// Factory function (<c>Func&lt;DataStorage&gt;</c>) invoked when the server needs a <c>DataStorage</c> database context.
    /// <c>readonly</c> ensures the field is assigned only in the constructor.
    /// </summary>
    private readonly Func<DataStorage> _storageFactory;

    /// <summary>
    /// Holds the caller-supplied <c>DataStorage</c> instance when using the single-instance constructor;
    /// <c>null</c> when the server creates and disposes short-lived contexts per request via <c>_storageFactory</c>.
    /// </summary>
    private readonly DataStorage? _ownedStorage;

    /// <summary>
    /// Asynchronous mutual-exclusion lock (<c>SemaphoreSlim(1, 1)</c>) ensuring only one sync batch writes to SQLite at a time.
    /// Unlike C#'s <c>lock</c> keyword, <c>SemaphoreSlim.WaitAsync</c> supports <c>await</c> without blocking a thread.
    /// </summary>
    private readonly SemaphoreSlim _dbLock = new(1, 1);

    /// <summary>
    /// Internal cancellation signal triggered during <c>Dispose()</c> to stop listening loops and the UDP beacon.
    /// </summary>
    private readonly CancellationTokenSource _shutdown = new();

    /// <summary>
    /// Parsed IP address (for example, <c>0.0.0.0</c> or <c>127.0.0.1</c>) that the TCP listener binds to.
    /// </summary>
    private readonly IPAddress _bindAddress;

    /// <summary>
    /// Human-readable host label shown in console startup logs (for example, &quot;+&quot; or &quot;localhost&quot;).
    /// </summary>
    private readonly string _listenHostDisplay;

    /// <summary>
    /// TCP port requested during construction (0 lets the OS pick an ephemeral free port).
    /// </summary>
    private readonly int _httpPort;

    /// <summary>
    /// UDP port used for LAN discovery broadcasts (0 or negative disables the discovery beacon).
    /// </summary>
    private readonly int _discoveryPort;

    /// <summary>
    /// File path of the SQLite database printed in startup diagnostics.
    /// </summary>
    private readonly string _databasePath;

    /// <summary>
    /// Active TCP socket listener accepting incoming HTTP connections; <c>null</c> when stopped.
    /// </summary>
    private TcpListener? _listener;

    /// <summary>
    /// Background task running the periodic UDP discovery beacon while the server is active.
    /// </summary>
    private Task? _udpTask;

    /// <summary>
    /// Running counter of newly inserted BLE telegrams; updated atomically via <c>Interlocked</c> for thread safety.
    /// </summary>
    private long _totalSyncedTelegrams;

    /// <summary>
    /// Indicates whether the TCP listener is actively accepting connections.
    /// Marked <c>volatile</c> so reads from other threads always see the latest value without stale CPU caching.
    /// </summary>
    private volatile bool _isListening;

    /// <summary>
    /// Tracks whether <c>Dispose()</c> has already been called to make cleanup idempotent.
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// Gets the HTTP port configured when this server was constructed.
    /// The <c>=&gt;</c> syntax defines a read-only expression-bodied property.
    /// </summary>
    public int ConfiguredHttpPort => _httpPort;

    /// <summary>
    /// Gets the UDP discovery port configured when this server was constructed.
    /// </summary>
    public int ConfiguredDiscoveryPort => _discoveryPort;

    /// <summary>
    /// Gets the actual TCP port bound by the OS after <see cref="StartAsync()"/> begins listening
    /// (especially useful when <c>httpPort</c> was 0).
    /// </summary>
    public int BoundHttpPort { get; private set; }

    /// <summary>
    /// Gets whether the HTTP TCP listener is currently running and accepting client connections.
    /// </summary>
    public bool IsListening => _isListening;

    /// <summary>
    /// Gets the total number of new BLE telegrams persisted since this server instance was created,
    /// read atomically via <c>Interlocked.Read</c> to avoid torn 64-bit reads across threads.
    /// </summary>
    public long TotalSyncedTelegrams => Interlocked.Read(ref _totalSyncedTelegrams);

    /// <summary>
    /// Gets the UTC timestamp of the most recent successful sync that inserted at least one new telegram, or <c>null</c> if none yet.
    /// </summary>
    public DateTime? LastSyncUtc { get; private set; }

    /// <summary>
    /// Gets the last error message encountered while accepting or processing HTTP requests, or <c>null</c> after a clean sync.
    /// </summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Event raised after a batch inserts new telegrams, passing the inserted count and UTC timestamp.
    /// The <c>?</c> makes the event nullable so it is safe when no subscribers are attached.
    /// </summary>
    public event Action<int, DateTime>? TelegramsSynced;

    /// <summary>
    /// Event raised after new <c>BleAdvertisement</c> entities are saved to SQLite, passing the newly persisted list.
    /// </summary>
    public event Action<IReadOnlyList<BleAdvertisement>>? AdvertisementsPersisted;

    /// <summary>
    /// Initializes a new <see cref="HttpSyncServer"/> that reuses a single caller-provided <see cref="DataStorage"/> instance.
    /// </summary>
    /// <param name="storage">Existing <c>DataStorage</c> context to reuse across sync batches.</param>
    /// <param name="httpPort">TCP port for HTTP sync requests (defaults to 5000).</param>
    /// <param name="discoveryPort">UDP port for LAN discovery broadcasts (defaults to 8888; 0 disables broadcasts).</param>
    /// <param name="listenHost">Host/IP binding string such as &quot;+&quot; (all interfaces), &quot;localhost&quot;, or a specific IP.</param>
    public HttpSyncServer(
        DataStorage storage,
        int httpPort = DefaultHttpPort,
        int discoveryPort = DefaultDiscoveryPort,
        string? listenHost = "+")
    {
        // Guard clause: fail immediately with ArgumentNullException if the caller passed null.
        ArgumentNullException.ThrowIfNull(storage);
        _ownedStorage = storage;
        _databasePath = storage.Path;
        // Wrap the single storage instance in a lambda (() => storage) so both constructors share one factory field.
        _storageFactory = () => storage;
        _httpPort = httpPort;
        _discoveryPort = discoveryPort;
        _listenHostDisplay = string.IsNullOrWhiteSpace(listenHost) ? "+" : listenHost.Trim();
        _bindAddress = ResolveBindAddress(listenHost);
        BoundHttpPort = httpPort;
    }

    /// <summary>
    /// Initializes a new <see cref="HttpSyncServer"/> that creates a fresh <see cref="DataStorage"/> context per sync batch
    /// using the supplied factory delegate.
    /// </summary>
    /// <param name="storageFactory">Delegate called to create a <c>DataStorage</c> instance for each database write.</param>
    /// <param name="databasePath">Filesystem path of the SQLite database (used for diagnostic logging).</param>
    /// <param name="httpPort">TCP port for HTTP sync requests (defaults to 5000).</param>
    /// <param name="discoveryPort">UDP port for LAN discovery broadcasts (defaults to 8888; 0 disables broadcasts).</param>
    /// <param name="listenHost">Host/IP binding string such as &quot;+&quot;, &quot;localhost&quot;, or a specific IP.</param>
    public HttpSyncServer(
        Func<DataStorage> storageFactory,
        string databasePath,
        int httpPort = DefaultHttpPort,
        int discoveryPort = DefaultDiscoveryPort,
        string? listenHost = "+")
    {
        // Validate storageFactory with the null-coalescing throw expression (?? throw ...).
        _storageFactory = storageFactory ?? throw new ArgumentNullException(nameof(storageFactory));
        _databasePath = databasePath;
        _httpPort = httpPort;
        _discoveryPort = discoveryPort;
        _listenHostDisplay = string.IsNullOrWhiteSpace(listenHost) ? "+" : listenHost.Trim();
        _bindAddress = ResolveBindAddress(listenHost);
        BoundHttpPort = httpPort;
    }

    /// <summary>
    /// Starts the HTTP sync server and runs until <see cref="Dispose"/> is called.
    /// Convenience overload that delegates to <see cref="StartAsync(CancellationToken)"/> with <c>CancellationToken.None</c>.
    /// </summary>
    /// <returns>A <c>Task</c> representing the lifetime of the listening loop.</returns>
    public Task StartAsync() => StartAsync(CancellationToken.None);

    /// <summary>
    /// Starts the TCP HTTP listener and optional UDP discovery beacon, accepting incoming Android sync
    /// connections until cancelled or disposed.
    /// </summary>
    /// <param name="cancellationToken">External cancellation token used by the host application to stop the server gracefully.</param>
    /// <returns>A <c>Task</c> that completes when the listener shuts down.</returns>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Prevent starting a server instance that has already been disposed.
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Create and configure the underlying TCP socket listener.
        var listener = new TcpListener(_bindAddress, _httpPort);
        // If listening on IPv6 Any ("::"), enable DualMode so IPv4 clients can connect on the same socket.
        if (_bindAddress.Equals(IPAddress.IPv6Any))
            listener.Server.DualMode = true;
        // Allow quick re-binding to the same port right after a restart without waiting for TIME_WAIT sockets.
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listener = listener;

        // Combine internal _shutdown token and caller's cancellationToken into one linked token so either stops the server.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, cancellationToken);
        // Register a callback that stops the TcpListener socket immediately on cancellation so AcceptTcpClientAsync unblocks.
        using var stopReg = linked.Token.Register(() =>
        {
            _isListening = false;
            try { listener.Stop(); } catch { }
        });

        try
        {
            // Begin listening for TCP connections and record the actual bound port (important if _httpPort was 0).
            listener.Start();
            BoundHttpPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _isListening = true;

            // Launch the UDP LAN discovery broadcaster in the background if a valid discovery port was configured.
            if (_discoveryPort > 0)
                _udpTask = Task.Run(() => RunDiscoveryBeacon(BoundHttpPort, _discoveryPort, linked.Token), linked.Token);

            Console.WriteLine($"[HTTP Sync] Listening on http://{_listenHostDisplay}:{BoundHttpPort}/api/sync/");
            Console.WriteLine($"[HTTP Sync] Database: {_databasePath}");

            // Main accept loop: wait for each incoming TCP client and hand it off to a background task.
            while (!linked.Token.IsCancellationRequested)
            {
                try
                {
                    // Asynchronously wait for the next Android/HTTP client TCP connection.
                    TcpClient client = await listener.AcceptTcpClientAsync(linked.Token).ConfigureAwait(false);
                    // Fire-and-forget ("_ =") each client handler on the thread pool so slow clients do not block others.
                    _ = Task.Run(() => ProcessClientAsync(client, linked.Token), linked.Token);
                }
                // Expected exceptions during clean shutdown/cancellation: exit the loop silently.
                catch (OperationCanceledException) when (linked.Token.IsCancellationRequested)
                {
                    break;
                }
                catch (SocketException) when (linked.Token.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException) when (linked.Token.IsCancellationRequested)
                {
                    break;
                }
                // Transient socket errors while still running: record LastError, pause briefly, and keep listening.
                catch (SocketException ex)
                {
                    LastError = ex.Message;
                    if (linked.Token.IsCancellationRequested)
                        break;
                    await Task.Delay(250, linked.Token).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            // Always clear listening state and stop/detach the TcpListener when exiting StartAsync.
            _isListening = false;
            try { listener.Stop(); } catch { }
            if (ReferenceEquals(_listener, listener))
                _listener = null;
        }
    }

    /// <summary>
    /// Parses an Android BLE sync JSON payload and persists new advertisements into SQLite safely,
    /// deduplicating against both existing database rows and duplicates within the same upload batch.
    /// </summary>
    /// <param name="jsonBody">Raw JSON text expected to contain an array of BLE advertisement objects.</param>
    /// <param name="cancellationToken">Optional cancellation token for async locking and database operations.</param>
    /// <returns>An <see cref="AndroidSyncResult"/> listing verified IDs and how many new rows were inserted.</returns>
    public async Task<AndroidSyncResult> ProcessSyncPayloadAsync(string jsonBody, CancellationToken cancellationToken = default)
    {
        var verifiedIds = new List<long>();
        int insertedCount = 0;
        List<BleAdvertisement>? persistedEntities = null;

        // Parse the JSON string into a disposable DOM tree; "using" releases pooled buffers afterward.
        using JsonDocument document = JsonDocument.Parse(jsonBody);
        // Guard clause: reject anything whose top-level JSON value is not a [...] array.
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return new AndroidSyncResult(false, verifiedIds, 0, "Expected JSON array.");

        // Acquire the async semaphore lock so concurrent HTTP requests do not race on deduplication or SQLite writes.
        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Step 1: Parse every JSON object in the array into a BleAdvertisement entity, an optional remote ID, and a dedup key.
            var parsedItems = new List<(long? RemoteId, BleAdvertisement Entity, string DedupKey)>();
            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                BleAdvertisement telegram = MapTelegram(item);
                string dedupKey = BuildDedupKey(telegram);
                if (TryGetInt64(item, new[] { "id", "Id", "ID" }, out long remoteId))
                {
                    parsedItems.Add((remoteId, telegram, dedupKey));
                }
                else
                {
                    parsedItems.Add((null, telegram, dedupKey));
                }
            }

            // Only hit SQLite if the uploaded JSON array actually contained at least one item.
            if (parsedItems.Count > 0)
            {
                // Step 2: Compute the min/max timestamps in this batch so we only query a narrow time window in SQLite.
                DateTime minTs = parsedItems[0].Entity.RecievedAt;
                DateTime maxTs = parsedItems[0].Entity.RecievedAt;
                for (int i = 1; i < parsedItems.Count; i++)
                {
                    DateTime ts = parsedItems[i].Entity.RecievedAt;
                    if (ts < minTs) minTs = ts;
                    if (ts > maxTs) maxTs = ts;
                }

                // Expand the query window by +/- 1 second (clamped to DateTime bounds) to tolerate minor rounding.
                DateTime windowStart = minTs > DateTime.MinValue.AddSeconds(1) ? minTs.AddSeconds(-1) : DateTime.MinValue;
                DateTime windowEnd = maxTs < DateTime.MaxValue.AddSeconds(-1) ? maxTs.AddSeconds(1) : DateTime.MaxValue;

                // Step 3: Retry database read/dedup/insert up to 4 times in case SQLite reports a transient lock.
                const int maxRetries = 4;
                for (int attempt = 1; attempt <= maxRetries; attempt++)
                {
                    try
                    {
                        // Obtain a DataStorage context; only dispose it if the factory created a new one for this call.
                        DataStorage storage = _storageFactory();
                        bool disposeStorage = !ReferenceEquals(storage, _ownedStorage);
                        try
                        {
                            // Fetch only the 3 fields needed to build dedup keys within the batch's timestamp window.
                            var existingRows = await storage.BLEDataSet
                                .Where(b => b.RecievedAt >= windowStart && b.RecievedAt <= windowEnd)
                                .Select(b => new { b.DeviceAddress, b.RecievedAt, b.ManufacturerDataHex })
                                .ToListAsync(cancellationToken)
                                .ConfigureAwait(false);

                            // Put existing dedup keys into a HashSet for O(1) instant lookup.
                            var existingKeys = new HashSet<string>(existingRows.Count, StringComparer.Ordinal);
                            foreach (var row in existingRows)
                            {
                                existingKeys.Add(BuildDedupKey(row.DeviceAddress, row.RecievedAt, row.ManufacturerDataHex));
                            }

                            var toInsert = new List<(long? RemoteId, BleAdvertisement Entity)>(parsedItems.Count);
                            var seenKeysInBatch = new HashSet<string>(StringComparer.Ordinal);
                            var seenRemoteIdsInBatch = new HashSet<long>();
                            // Reset verifiedIds on each retry attempt so partial state from a failed attempt is never duplicated.
                            verifiedIds.Clear();

                            // Step 4: Filter out items already in SQLite or duplicated earlier in the same JSON array.
                            foreach (var (remoteId, entity, dedupKey) in parsedItems)
                            {
                                // If this remote phone ID was already processed in this batch, acknowledge it without re-inserting.
                                if (remoteId.HasValue && !seenRemoteIdsInBatch.Add(remoteId.Value))
                                {
                                    verifiedIds.Add(remoteId.Value);
                                    continue;
                                }

                                // If an identical telegram already exists in SQLite (or earlier in this batch), acknowledge & skip insert.
                                if (existingKeys.Contains(dedupKey) || !seenKeysInBatch.Add(dedupKey))
                                {
                                    if (remoteId.HasValue)
                                        verifiedIds.Add(remoteId.Value);
                                    continue;
                                }

                                toInsert.Add((remoteId, entity));
                            }

                            // Step 5: Bulk-insert all genuinely new telegrams in one transaction.
                            if (toInsert.Count > 0)
                            {
                                await storage.BLEDataSet.AddRangeAsync(toInsert.Select(x => x.Entity), cancellationToken).ConfigureAwait(false);
                                await storage.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                                // Acknowledge each inserted item using the phone's remote ID (or fallback to the new SQLite Id).
                                foreach (var (remoteId, entity) in toInsert)
                                    verifiedIds.Add(remoteId ?? entity.Id);
                                insertedCount = toInsert.Count;
                                persistedEntities = toInsert.Select(x => x.Entity).ToList();
                                storage.ChangeTracker.Clear();
                            }
                            // Success: exit the retry loop.
                            break;
                        }
                        finally
                        {
                            // Clean up short-lived DataStorage instances even if an exception occurred.
                            if (disposeStorage)
                                storage.Dispose();
                        }
                    }
                    // If the caller cancelled, propagate cancellation immediately without retrying.
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    // On transient errors (when retries remain), back off linearly (150ms, 300ms, 450ms) and retry.
                    catch when (attempt < maxRetries)
                    {
                        await Task.Delay(attempt * 150, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        finally
        {
            // Always release _dbLock even if parsing or database work throws an exception.
            _dbLock.Release();
        }

        // Step 6: Outside the DB lock, update metrics and notify subscribers if any new rows were persisted.
        if (insertedCount > 0)
        {
            Interlocked.Add(ref _totalSyncedTelegrams, insertedCount);
            DateTime now = DateTime.UtcNow;
            LastSyncUtc = now;
            LastError = null;
            // "?." safely invokes the event only if at least one listener is subscribed.
            TelegramsSynced?.Invoke(insertedCount, now);
            // Pattern matching "{ Count: > 0 }" checks both non-null and non-empty in one expression.
            if (persistedEntities is { Count: > 0 })
                AdvertisementsPersisted?.Invoke(persistedEntities);
        }

        return new AndroidSyncResult(true, verifiedIds, insertedCount);
    }

    /// <summary>
    /// Handles a single accepted TCP client connection: reads its HTTP/1.1 request, validates the route
    /// and method, reads the body (fixed-length or chunked), processes the JSON sync payload, and writes the HTTP response.
    /// </summary>
    /// <param name="client">Connected TCP client representing one HTTP request from an Android phone or client.</param>
    /// <param name="cancellationToken">Cancellation token tied to server shutdown.</param>
    /// <returns>A <c>Task</c> representing the lifetime of handling this connection.</returns>
    private async Task ProcessClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            // Dispose the TcpClient automatically when the request finishes.
            using (client)
            {
                // Disable Nagle's algorithm (NoDelay) so small HTTP responses are sent immediately without delay.
                client.NoDelay = true;
                client.ReceiveTimeout = 30_000;
                client.SendTimeout = 30_000;

                // "await using" asynchronously disposes the NetworkStream when leaving this method.
                await using NetworkStream stream = client.GetStream();

                // Read up to the HTTP header terminator (\r\n\r\n) plus any body bytes that arrived in the same packet.
                var headerRead = await ReadHttpHeadersAsync(stream, cancellationToken).ConfigureAwait(false);
                // If the client disconnected before sending complete headers, quietly close the connection.
                if (headerRead is null)
                    return;

                // Deconstruct the returned tuple into headerText and any initial bodyPrefix bytes.
                var (headerText, bodyPrefix) = headerRead.Value;
                // Parse the HTTP request line (method + path) and header key-value pairs.
                if (!TryParseRequest(headerText, out string method, out string path, out var headers))
                {
                    await WriteStatusResponseAsync(stream, 400, "Bad Request", cancellationToken).ConfigureAwait(false);
                    return;
                }

                // Only the /api/sync route is supported; return 404 for any other URL path.
                if (!IsSyncRoute(path))
                {
                    await WriteStatusResponseAsync(stream, 404, "Not Found", cancellationToken).ConfigureAwait(false);
                    return;
                }

                // Only HTTP POST is accepted on /api/sync; reject GET/PUT/etc. with 405 Method Not Allowed.
                if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteStatusResponseAsync(stream, 405, "Method Not Allowed", cancellationToken).ConfigureAwait(false);
                    return;
                }

                // Support HTTP "Expect: 100-continue" clients (e.g. HttpClient/OkHttp) by confirming we are ready for the body.
                if (headers.TryGetValue("Expect", out string? expect) &&
                    expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    await stream.WriteAsync(cont, cancellationToken).ConfigureAwait(false);
                }

                // Read the request body according to Transfer-Encoding (chunked) or Content-Length.
                byte[] bodyBytes;
                try
                {
                    if (headers.TryGetValue("Transfer-Encoding", out string? te) &&
                        te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
                    {
                        bodyBytes = await ReadChunkedBodyAsync(stream, bodyPrefix, cancellationToken).ConfigureAwait(false);
                    }
                    else if (headers.TryGetValue("Content-Length", out string? clText) &&
                             long.TryParse(clText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long contentLength))
                    {
                        // Guard against negative or oversized Content-Length headers.
                        if (contentLength < 0)
                        {
                            await WriteStatusResponseAsync(stream, 400, "Bad Request", cancellationToken).ConfigureAwait(false);
                            return;
                        }
                        if (contentLength > MaxRequestBodyBytes)
                        {
                            await WriteStatusResponseAsync(stream, 413, "Payload Too Large", cancellationToken).ConfigureAwait(false);
                            return;
                        }
                        bodyBytes = await ReadFixedBodyAsync(stream, bodyPrefix, (int)contentLength, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        // Neither chunked nor Content-Length specified: use whatever bytes followed the headers.
                        bodyBytes = bodyPrefix;
                    }
                }
                catch (PayloadTooLargeException)
                {
                    // Chunked body exceeded MaxRequestBodyBytes: reply with HTTP 413 Payload Too Large.
                    await WriteStatusResponseAsync(stream, 413, "Payload Too Large", cancellationToken).ConfigureAwait(false);
                    return;
                }

                // Decode the raw body bytes into text using the Content-Type charset (defaulting to UTF-8).
                Encoding encoding = ResolveEncoding(headers.GetValueOrDefault("Content-Type"));
                string jsonBody = encoding.GetString(bodyBytes);

                try
                {
                    // Parse, deduplicate, and save the uploaded BLE telegrams, then send a JSON receipt back to the phone.
                    var result = await ProcessSyncPayloadAsync(jsonBody, cancellationToken).ConfigureAwait(false);
                    if (!result.IsValid)
                    {
                        await WriteJsonResponseAsync(stream, 400, "Bad Request",
                            new { status = "invalid", verified_ids = result.VerifiedIds }, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    await WriteJsonResponseAsync(stream, 200, "OK",
                        new { status = "verified", verified_ids = result.VerifiedIds }, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // JSON syntax errors or unrecovered database errors return HTTP 500 with details for troubleshooting.
                    LastError = ex.Message;
                    Console.WriteLine($"[HTTP Sync Error] {ex.Message}");
                    await WriteJsonResponseAsync(stream, 500, "Internal Server Error",
                        new { status = "error", error = ex.Message, verified_ids = Array.Empty<long>() }, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown while a client connection was active: ignore silently.
        }
        catch (Exception ex)
        {
            // Catch unexpected socket/I/O failures so a single broken client never crashes the background task.
            LastError = ex.Message;
            Console.WriteLine($"[HTTP Sync Error] {ex.Message}");
        }
    }

    /// <summary>
    /// Internal marker exception thrown when a chunked HTTP request body exceeds <see cref="MaxRequestBodyBytes"/>.
    /// </summary>
    private sealed class PayloadTooLargeException : Exception { }

    /// <summary>
    /// Reads raw bytes from the TCP stream until the HTTP header terminator (<c>\r\n\r\n</c>) is found
    /// or <see cref="MaxHeaderBytes"/> is reached. Any body bytes already read in the same TCP packet are returned as <c>BodyPrefix</c>.
    /// </summary>
    /// <param name="stream">Connected client <c>NetworkStream</c>.</param>
    /// <param name="cancellationToken">Cancellation token for async stream reads.</param>
    /// <returns>A nullable tuple containing the ASCII header text and any initial body bytes, or <c>null</c> if incomplete/EOF.</returns>
    private static async Task<(string HeaderText, byte[] BodyPrefix)?> ReadHttpHeadersAsync(
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        // Temporary 8 KiB read chunk buffer and an expandable MemoryStream holding bytes received so far.
        var buffer = new byte[8192];
        using var ms = new MemoryStream(4096);

        // Keep reading until we hit the 64 KiB header safety limit.
        while (ms.Length < MaxHeaderBytes)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, MaxHeaderBytes - (int)ms.Length)), cancellationToken).ConfigureAwait(false);
            // read == 0 means the client closed the TCP connection cleanly before finishing headers.
            if (read == 0)
                return null;

            ms.Write(buffer, 0, read);
            // Inspect the MemoryStream's underlying buffer directly without allocating a new array each iteration.
            byte[] current = ms.GetBuffer();
            int total = (int)ms.Length;
            int headerEnd = FindHeaderTerminator(current.AsSpan(0, total));
            if (headerEnd >= 0)
            {
                // Decode everything before "\r\n\r\n" as ASCII HTTP header text.
                string headerText = Encoding.ASCII.GetString(current, 0, headerEnd);
                // Any bytes after the 4-byte "\r\n\r\n" separator belong to the start of the HTTP body.
                int bodyStart = headerEnd + 4;
                byte[] prefix = total > bodyStart
                    ? current.AsSpan(bodyStart, total - bodyStart).ToArray()
                    : Array.Empty<byte>();
                return (headerText, prefix);
            }
        }

        // Exceeded MaxHeaderBytes without seeing "\r\n\r\n": abort safely by returning null.
        return null;
    }

    /// <summary>
    /// Scans a byte span for the standard HTTP blank-line header terminator (<c>\r\n\r\n</c>).
    /// </summary>
    /// <param name="span">Read-only view over received header bytes.</param>
    /// <returns>Zero-based index of the start of <c>\r\n\r\n</c>, or <c>-1</c> if not found yet.</returns>
    private static int FindHeaderTerminator(ReadOnlySpan<byte> span)
    {
        // Stop at span.Length - 4 so checking i..i+3 never reads past the end of the span.
        for (int i = 0; i <= span.Length - 4; i++)
        {
            if (span[i] == '\r' && span[i + 1] == '\n' && span[i + 2] == '\r' && span[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Parses raw HTTP/1.1 header text into the HTTP method, normalized URL path, and case-insensitive header dictionary.
    /// </summary>
    /// <param name="headerText">ASCII header block prior to <c>\r\n\r\n</c>.</param>
    /// <param name="method">Output HTTP verb (for example, &quot;POST&quot;).</param>
    /// <param name="path">Output URL path without query string (for example, &quot;/api/sync&quot;).</param>
    /// <param name="headers">Output case-insensitive dictionary of HTTP header names and values.</param>
    /// <returns><c>true</c> if the request line had at least a method and target; otherwise <c>false</c>.</returns>
    private static bool TryParseRequest(
        string headerText,
        out string method,
        out string path,
        out Dictionary<string, string> headers)
    {
        method = string.Empty;
        path = string.Empty;
        // HTTP header names are case-insensitive per RFC 9110, so use OrdinalIgnoreCase.
        headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Split into lines at CRLF ("\r\n"). Line 0 is the request line (e.g. "POST /api/sync HTTP/1.1").
        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0)
            return false;

        string[] requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 2)
            return false;

        method = requestLine[0];
        string target = requestLine[1];
        // Handle absolute-form URIs (e.g., proxies sending "http://host:5000/api/sync") as well as origin-form "/api/sync".
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
                path = uri.AbsolutePath;
            else
                path = target;
        }
        else
        {
            // Strip any "?query=..." suffix using C# range slicing (target[..qIdx]).
            int qIdx = target.IndexOf('?');
            path = qIdx >= 0 ? target[..qIdx] : target;
        }

        // Parse remaining "Header-Name: Value" lines into the dictionary, joining repeated headers with ", ".
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;

            string key = line[..colon].Trim();
            string val = line[(colon + 1)..].Trim();
            if (headers.TryGetValue(key, out string? existing))
                headers[key] = $"{existing}, {val}";
            else
                headers[key] = val;
        }

        return true;
    }

    /// <summary>
    /// Checks whether the parsed request path targets the <c>/api/sync</c> endpoint (with or without a trailing slash).
    /// </summary>
    /// <param name="path">Normalized URL path from the HTTP request line.</param>
    /// <returns><c>true</c> if the path matches <c>/api/sync</c> case-insensitively; otherwise <c>false</c>.</returns>
    private static bool IsSyncRoute(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string trimmed = path.TrimEnd('/');
        return string.Equals(trimmed, "/api/sync", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads an exact number of HTTP body bytes specified by <c>Content-Length</c>,
    /// combining any <paramref name="prefix"/> bytes already buffered with further reads from <paramref name="stream"/>.
    /// </summary>
    /// <param name="stream">Client TCP stream.</param>
    /// <param name="prefix">Body bytes that arrived together with the HTTP headers.</param>
    /// <param name="contentLength">Exact expected total body byte count.</param>
    /// <param name="cancellationToken">Cancellation token for async reads.</param>
    /// <returns>Complete body byte array of length <paramref name="contentLength"/>.</returns>
    private static async Task<byte[]> ReadFixedBodyAsync(
        NetworkStream stream,
        byte[] prefix,
        int contentLength,
        CancellationToken cancellationToken)
    {
        // Fast path for empty bodies.
        if (contentLength == 0)
            return Array.Empty<byte>();

        // Allocate the exact destination array and copy any already-received prefix bytes first.
        var result = new byte[contentLength];
        int copied = Math.Min(prefix.Length, contentLength);
        if (copied > 0)
            Buffer.BlockCopy(prefix, 0, result, 0, copied);

        // Keep reading from the network until all contentLength bytes have arrived.
        int offset = copied;
        while (offset < contentLength)
        {
            int read = await stream.ReadAsync(result.AsMemory(offset, contentLength - offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException("Unexpected end of stream while reading HTTP request body.");
            offset += read;
        }

        return result;
    }

    /// <summary>
    /// Decodes an HTTP/1.1 <c>Transfer-Encoding: chunked</c> request body into a contiguous byte array,
    /// enforcing <see cref="MaxRequestBodyBytes"/>.
    /// </summary>
    /// <param name="stream">Client TCP stream.</param>
    /// <param name="prefix">Any initial body bytes already read alongside the headers.</param>
    /// <param name="cancellationToken">Cancellation token for async reads.</param>
    /// <returns>The reassembled body bytes after stripping chunk size markers and trailers.</returns>
    private static async Task<byte[]> ReadChunkedBodyAsync(
        NetworkStream stream,
        byte[] prefix,
        CancellationToken cancellationToken)
    {
        var reader = new BufferedStreamReader(stream, prefix);
        using var output = new MemoryStream();

        // Loop over HTTP chunks: each chunk starts with a hex byte count line, followed by data, then CRLF.
        while (true)
        {
            string sizeLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            // Strip optional chunk extensions (";ext=val") if present after the hex size.
            int semi = sizeLine.IndexOf(';');
            if (semi >= 0)
                sizeLine = sizeLine[..semi];

            // Parse the hexadecimal chunk length.
            if (!int.TryParse(sizeLine.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int chunkSize) || chunkSize < 0)
                throw new InvalidDataException($"Invalid HTTP chunk size '{sizeLine}'.");

            // A 0-length chunk signals the end of the chunked body; consume any optional trailer headers until an empty line.
            if (chunkSize == 0)
            {
                // Consume trailing header/empty line
                while (true)
                {
                    string trailer = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (trailer.Length == 0)
                        break;
                }
                break;
            }

            // Enforce the 16 MiB total body limit before allocating/copying the next chunk.
            if (output.Length + chunkSize > MaxRequestBodyBytes)
                throw new PayloadTooLargeException();

            // Copy exactly chunkSize payload bytes into output, then consume the trailing "\r\n" line ending.
            await reader.ReadExactIntoAsync(output, chunkSize, cancellationToken).ConfigureAwait(false);
            await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false); // CRLF after chunk
        }

        return output.ToArray();
    }

    /// <summary>
    /// Minimal buffered reader over a <see cref="NetworkStream"/> that supports both line-oriented reads
    /// (for chunk size headers) and exact-byte reads (for chunk payloads) starting from an initial buffer.
    /// </summary>
    private sealed class BufferedStreamReader
    {
        private readonly NetworkStream _stream;
        private readonly byte[] _ioBuffer = new byte[8192];
        private byte[] _pending;
        private int _offset;
        private int _count;

        /// <summary>
        /// Initializes the buffered reader with an underlying stream and any already-received initial bytes.
        /// </summary>
        /// <param name="stream">Underlying TCP <c>NetworkStream</c>.</param>
        /// <param name="initial">Bytes already read from the stream after the HTTP headers.</param>
        public BufferedStreamReader(NetworkStream stream, byte[] initial)
        {
            _stream = stream;
            _pending = new byte[Math.Max(8192, initial.Length)];
            if (initial.Length > 0)
            {
                Buffer.BlockCopy(initial, 0, _pending, 0, initial.Length);
                _count = initial.Length;
            }
        }

        /// <summary>
        /// Reads one ASCII line terminated by <c>\n</c> (stripping any trailing <c>\r</c>).
        /// </summary>
        /// <param name="ct">Cancellation token for async stream reads.</param>
        /// <returns>The decoded ASCII line without line-ending characters.</returns>
        public async Task<string> ReadLineAsync(CancellationToken ct)
        {
            using var line = new MemoryStream(64);
            while (true)
            {
                // Search buffered bytes for '\n'; if found, copy everything before it and return the trimmed ASCII string.
                for (int i = _offset; i < _offset + _count; i++)
                {
                    if (_pending[i] == (byte)'\n')
                    {
                        int len = i - _offset;
                        if (len > 0)
                            line.Write(_pending, _offset, len);
                        _offset = i + 1;
                        _count -= (len + 1);
                        byte[] arr = line.ToArray();
                        // arr[^1] accesses the last byte; strip '\r' if the line ended with CRLF.
                        int trimLen = arr.Length > 0 && arr[^1] == (byte)'\r' ? arr.Length - 1 : arr.Length;
                        return Encoding.ASCII.GetString(arr, 0, trimLen);
                    }
                }

                // No '\n' in the current buffer yet: append all pending bytes to line and refill from the socket.
                if (_count > 0)
                {
                    line.Write(_pending, _offset, _count);
                    _offset = 0;
                    _count = 0;
                }

                int read = await _stream.ReadAsync(_ioBuffer, ct).ConfigureAwait(false);
                if (read == 0)
                    throw new EndOfStreamException("Unexpected end of stream in chunked HTTP body.");

                if (read > _pending.Length)
                    _pending = new byte[read];
                Buffer.BlockCopy(_ioBuffer, 0, _pending, 0, read);
                _offset = 0;
                _count = read;
            }
        }

        /// <summary>
        /// Copies an exact number of bytes (<paramref name="length"/>) from the buffered stream into <paramref name="destination"/>.
        /// </summary>
        /// <param name="destination">Output stream receiving the chunk payload bytes.</param>
        /// <param name="length">Exact byte count to transfer.</param>
        /// <param name="ct">Cancellation token for async reads.</param>
        /// <returns>A <c>Task</c> that completes once all <paramref name="length"/> bytes have been written.</returns>
        public async Task ReadExactIntoAsync(Stream destination, int length, CancellationToken ct)
        {
            int remaining = length;
            // Drain any buffered bytes already sitting in _pending before reading more from the network.
            if (_count > 0)
            {
                int take = Math.Min(_count, remaining);
                destination.Write(_pending, _offset, take);
                _offset += take;
                _count -= take;
                remaining -= take;
            }

            // Read any remaining chunk bytes directly from the NetworkStream.
            while (remaining > 0)
            {
                int read = await _stream.ReadAsync(_ioBuffer.AsMemory(0, Math.Min(_ioBuffer.Length, remaining)), ct).ConfigureAwait(false);
                if (read == 0)
                    throw new EndOfStreamException("Unexpected end of stream in HTTP chunk payload.");
                destination.Write(_ioBuffer, 0, read);
                remaining -= read;
            }
        }
    }

    /// <summary>
    /// Determines the text <see cref="Encoding"/> declared in the HTTP <c>Content-Type</c> header, defaulting to UTF-8.
    /// </summary>
    /// <param name="contentType">Optional value of the <c>Content-Type</c> header (e.g. &quot;application/json; charset=utf-8&quot;).</param>
    /// <returns>The resolved <see cref="Encoding"/>, or <see cref="Encoding.UTF8"/> if missing or unrecognized.</returns>
    private static Encoding ResolveEncoding(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return Encoding.UTF8;

        // Look for a "charset=..." parameter and fall back to UTF-8 if it is absent or unknown.
        int idx = contentType.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            string charset = contentType[(idx + 8)..].Split(';')[0].Trim().Trim('"');
            try { return Encoding.GetEncoding(charset); } catch { }
        }

        return Encoding.UTF8;
    }

    /// <summary>
    /// Writes a minimal HTTP/1.1 status-only response (with <c>Content-Length: 0</c> and <c>Connection: close</c>).
    /// </summary>
    /// <param name="stream">Client <c>NetworkStream</c>.</param>
    /// <param name="statusCode">Numeric HTTP status code (e.g. 400, 404, 405, 413).</param>
    /// <param name="reasonPhrase">HTTP status text (e.g. &quot;Bad Request&quot;).</param>
    /// <param name="cancellationToken">Cancellation token for async writes.</param>
    /// <returns>A <c>Task</c> that completes once the response is flushed.</returns>
    private static async Task WriteStatusResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reasonPhrase,
        CancellationToken cancellationToken)
    {
        string header =
            $"HTTP/1.1 {statusCode} {reasonPhrase}\r\n" +
            "Content-Length: 0\r\n" +
            "Connection: close\r\n\r\n";
        byte[] bytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Serializes an object to JSON and sends it as a complete HTTP/1.1 <c>application/json</c> response.
    /// </summary>
    /// <param name="stream">Client <c>NetworkStream</c>.</param>
    /// <param name="statusCode">Numeric HTTP status code (e.g. 200, 400, 500).</param>
    /// <param name="reasonPhrase">HTTP status text (e.g. &quot;OK&quot;).</param>
    /// <param name="value">Object to serialize into the JSON response body.</param>
    /// <param name="cancellationToken">Cancellation token for async writes.</param>
    /// <returns>A <c>Task</c> that completes once headers and body have been flushed.</returns>
    private static async Task WriteJsonResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reasonPhrase,
        object value,
        CancellationToken cancellationToken)
    {
        // Serialize the response object to UTF-8 JSON bytes first so we know the exact Content-Length.
        byte[] body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value));
        string header =
            $"HTTP/1.1 {statusCode} {reasonPhrase}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Connection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Converts a host binding string (such as <c>&quot;+&quot;</c>, <c>&quot;localhost&quot;</c>, or an IP address)
    /// into a <see cref="IPAddress"/> that <see cref="TcpListener"/> can bind to.
    /// </summary>
    /// <param name="listenHost">Host string supplied to the server constructor.</param>
    /// <returns>The resolved <see cref="IPAddress"/> (defaults to <see cref="IPAddress.Any"/> for wildcard or unrecognized values).</returns>
    private static IPAddress ResolveBindAddress(string? listenHost)
    {
        if (string.IsNullOrWhiteSpace(listenHost))
            return IPAddress.Any;

        string host = listenHost.Trim();
        // Wildcard bindings ("+", "*", "0.0.0.0") listen on all IPv4 network adapters.
        if (host is "+" or "*" or "0.0.0.0")
            return IPAddress.Any;
        // Loopback bindings restrict connections strictly to the local machine.
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1")
            return IPAddress.Loopback;
        if (host == "::1")
            return IPAddress.IPv6Loopback;
        if (host == "::")
            return IPAddress.IPv6Any;

        return IPAddress.TryParse(host, out IPAddress? ip) ? ip : IPAddress.Any;
    }

    /// <summary>
    /// Maps a single JSON object from an Android upload payload into a <see cref="BleAdvertisement"/> entity,
    /// supporting multiple property naming conventions (camelCase, snake_case, PascalCase) and timestamp/payload formats.
    /// </summary>
    /// <param name="item">JSON object representing one scanned BLE advertisement from the phone.</param>
    /// <returns>A populated <see cref="BleAdvertisement"/> ready for deduplication and SQLite insertion.</returns>
    private static BleAdvertisement MapTelegram(JsonElement item)
    {
        // Start with the current local time as a fallback in case the JSON lacks a valid timestamp.
        var telegram = new BleAdvertisement
        {
            RecievedAt = DateTime.Now
        };

        // Try parsing an ISO-8601 date string first, converting UTC timestamps to local time to match local scanners;
        // if absent, fall back to a numeric Unix epoch millisecond timestamp.
        string? dateText = GetString(item, new[] { "recievedAt", "receivedAt", "received_at", "RecievedAt", "ReceivedAt" });
        if (!string.IsNullOrWhiteSpace(dateText)
            && DateTime.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime receivedAt))
        {
            telegram.RecievedAt = receivedAt.Kind == DateTimeKind.Utc
                ? receivedAt.ToLocalTime()
                : receivedAt;
        }
        else if (TryGetInt64(item, new[] { "timestamp", "Timestamp", "receivedAt", "received_at" }, out long epochMs))
        {
            telegram.RecievedAt = DateTimeOffset.FromUnixTimeMilliseconds(epochMs).LocalDateTime;
        }

        // Extract and trim the Bluetooth MAC address (using "?." so null stays null safely).
        telegram.DeviceAddress = GetString(item, new[] { "deviceAddress", "device_address", "DeviceAddress" })?.Trim();

        // Extract signal strength (RSSI) if provided as either a JSON number or numeric string.
        if (TryGetInt32(item, new[] { "rssi", "Rssi", "RSSI" }, out int rssi))
            telegram.Rssi = rssi;

        // Read hex-encoded manufacturer/raw payload string from any supported field name.
        telegram.ManufacturerDataHex = GetString(item,
            new[]
            {
                "manufacturerDataHex", "manufacturer_data_hex", "ManufacturerDataHex",
                "rawPayloadHex", "raw_payload_hex", "RawPayloadHex",
                "manufacturerData", "manufacturer_data"
            });

        // If raw advertisementData is also supplied (either as a JSON byte array [1, 2, ...] or a hex/base64 string), decode it.
        if (TryGetProperty(item, new[] { "advertisementData", "advertisement_data", "AdvertisementData", "data" }, out JsonElement dataElement))
        {
            if (dataElement.ValueKind == JsonValueKind.Array)
            {
                // Convert each numeric element in [0..255] into a byte.
                var bytes = new List<byte>();
                foreach (JsonElement value in dataElement.EnumerateArray())
                {
                    if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int byteValue)
                        && byteValue >= byte.MinValue && byteValue <= byte.MaxValue)
                    {
                        bytes.Add((byte)byteValue);
                    }
                }
                telegram.AdvertisementData = bytes.ToArray();
            }
            else if (dataElement.ValueKind == JsonValueKind.String)
            {
                string? hex = dataElement.GetString();
                telegram.AdvertisementData = ParseBytes(hex);
                // "??=" assigns ManufacturerDataHex only if it is currently null.
                telegram.ManufacturerDataHex ??= hex;
            }
        }

        // Cross-populate: if AdvertisementData is missing but ManufacturerDataHex exists, parse bytes from the hex string.
        if ((telegram.AdvertisementData is null || telegram.AdvertisementData.Length == 0)
            && !string.IsNullOrWhiteSpace(telegram.ManufacturerDataHex))
        {
            telegram.AdvertisementData = ParseBytes(telegram.ManufacturerDataHex);
        }

        // Normalize ManufacturerDataHex to canonical uppercase hex whenever AdvertisementData bytes are present.
        if (telegram.AdvertisementData is { Length: > 0 })
        {
            telegram.ManufacturerDataHex = Convert.ToHexString(telegram.AdvertisementData);
        }

        return telegram;
    }

    /// <summary>
    /// Builds a normalized deduplication key string for a <see cref="BleAdvertisement"/> entity.
    /// </summary>
    /// <param name="entity">Entity whose address, timestamp, and hex payload form the key.</param>
    /// <returns>A composite string uniquely identifying the telegram for duplicate detection.</returns>
    private static string BuildDedupKey(BleAdvertisement entity)
        => BuildDedupKey(entity.DeviceAddress, entity.RecievedAt, entity.ManufacturerDataHex);

    /// <summary>
    /// Builds a normalized deduplication key from device address, timestamp ticks, and uppercase hex payload.
    /// </summary>
    /// <param name="deviceAddress">BLE MAC address.</param>
    /// <param name="receivedAt">Local reception timestamp.</param>
    /// <param name="manufacturerDataHex">Hex-encoded payload string.</param>
    /// <returns>Pipe-delimited normalized deduplication key.</returns>
    private static string BuildDedupKey(string? deviceAddress, DateTime receivedAt, string? manufacturerDataHex)
        => $"{(deviceAddress ?? string.Empty).Trim().ToUpperInvariant()}|{receivedAt.Ticks}|{(manufacturerDataHex ?? string.Empty).Trim().ToUpperInvariant()}";

    /// <summary>
    /// Parses a string encoded as hexadecimal (with optional hyphens or spaces) or Base64 into a byte array.
    /// </summary>
    /// <param name="value">Input hex or Base64 text.</param>
    /// <returns>Decoded byte array, or <c>null</c> if the input is blank or invalid in both formats.</returns>
    private static byte[]? ParseBytes(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        // Strip common byte separators ("AA-BB CC") before testing whether the text is valid even-length hex.
        string text = value.Replace("-", string.Empty).Replace(" ", string.Empty);

        if (text.Length % 2 != 0)
            return null;

        // Try decoding as hexadecimal first if every character is a valid hex digit (0-9, A-F).
        try
        {
            if (text.All(Uri.IsHexDigit))
                return Convert.FromHexString(text);
        }
        catch (FormatException)
        {
        }

        // Fall back to Base64 decoding if the text was not valid hex.
        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Searches a <see cref="JsonElement"/> for the first matching property name from a list of candidate aliases.
    /// </summary>
    /// <param name="item">JSON object to inspect.</param>
    /// <param name="names">Ordered list of property names to check.</param>
    /// <param name="value">Found JSON property value, or <c>default</c> if none matched.</param>
    /// <returns><c>true</c> if any candidate property existed; otherwise <c>false</c>.</returns>
    private static bool TryGetProperty(JsonElement item, string[] names, out JsonElement value)
    {
        foreach (string name in names)
        {
            if (item.TryGetProperty(name, out value))
                return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Extracts a 32-bit integer from any matching JSON property, accepting either a JSON number or a numeric string.
    /// </summary>
    /// <param name="item">JSON object to inspect.</param>
    /// <param name="names">Candidate property names.</param>
    /// <param name="value">Parsed 32-bit integer value.</param>
    /// <returns><c>true</c> if a valid integer was found; otherwise <c>false</c>.</returns>
    private static bool TryGetInt32(JsonElement item, string[] names, out int value)
    {
        if (TryGetProperty(item, names, out JsonElement element))
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value))
                return true;
            if (element.ValueKind == JsonValueKind.String && int.TryParse(element.GetString(), out value))
                return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Extracts a 64-bit integer from any matching JSON property, accepting either a JSON number or an invariant-culture numeric string.
    /// </summary>
    /// <param name="item">JSON object to inspect.</param>
    /// <param name="names">Candidate property names.</param>
    /// <param name="value">Parsed 64-bit integer value.</param>
    /// <returns><c>true</c> if a valid 64-bit integer was found; otherwise <c>false</c>.</returns>
    private static bool TryGetInt64(JsonElement item, string[] names, out long value)
    {
        if (TryGetProperty(item, names, out JsonElement element))
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out value))
                return true;
            if (element.ValueKind == JsonValueKind.String && long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Extracts a string value from the first matching JSON property whose value kind is <see cref="JsonValueKind.String"/>.
    /// </summary>
    /// <param name="item">JSON object to inspect.</param>
    /// <param name="names">Candidate property names.</param>
    /// <returns>The string value if found; otherwise <c>null</c>.</returns>
    private static string? GetString(JsonElement item, string[] names)
        => TryGetProperty(item, names, out JsonElement element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    /// <summary>
    /// Periodically broadcasts a UDP discovery beacon (<c>ENOCEAN_PC_SERVER:&lt;port&gt;</c>) every 3 seconds
    /// so Android companion apps on the LAN can automatically discover this server's IP address and HTTP port.
    /// </summary>
    /// <param name="httpPort">Bound TCP port advertised in the beacon payload.</param>
    /// <param name="discoveryPort">Destination UDP port on which Android listeners wait for beacons.</param>
    /// <param name="cancellationToken">Token used to stop the broadcast loop when the server shuts down.</param>
    private static void RunDiscoveryBeacon(int httpPort, int discoveryPort, CancellationToken cancellationToken)
    {
        // Create a UDP socket enabled for broadcast packets to 255.255.255.255.
        using UdpClient udpClient = new();
        udpClient.EnableBroadcast = true;
        var globalBroadcastEndPoint = new IPEndPoint(IPAddress.Broadcast, discoveryPort);
        byte[] beaconData = Encoding.UTF8.GetBytes($"ENOCEAN_PC_SERVER:{httpPort}");

        Console.WriteLine($"[UDP Beacon] Broadcasting on port {discoveryPort}");

        while (!cancellationToken.IsCancellationRequested)
        {
            // First send subnet-directed broadcasts on every active IPv4 adapter (more reliable on multi-NIC/Wi-Fi setups).
            BroadcastOnActiveInterfaces(beaconData, discoveryPort, cancellationToken);

            // Also send to the global limited broadcast address (255.255.255.255).
            try
            {
                udpClient.Send(beaconData, beaconData.Length, globalBroadcastEndPoint);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Console.WriteLine($"[UDP Beacon Error] {ex.Message}");
            }

            // Sleep up to 3 seconds, waking immediately if cancellationToken is triggered.
            if (cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(3)))
                break;
        }
    }

    /// <summary>
    /// Enumerates all active non-loopback IPv4 network interfaces and sends a directed subnet UDP broadcast
    /// (e.g. <c>192.168.1.255</c>) from each interface's local IP address.
    /// </summary>
    /// <param name="beaconData">UTF-8 bytes of the beacon announcement message.</param>
    /// <param name="discoveryPort">Destination UDP port.</param>
    /// <param name="cancellationToken">Cancellation token checked between adapters.</param>
    private static void BroadcastOnActiveInterfaces(byte[] beaconData, int discoveryPort, CancellationToken cancellationToken)
    {
        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch
        {
            return;
        }

        foreach (NetworkInterface ni in interfaces)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            // Skip adapters that are down, loopback-only, or lack IPv4 support.
            if (ni.OperationalStatus != OperationalStatus.Up ||
                ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                !ni.Supports(NetworkInterfaceComponent.IPv4))
            {
                continue;
            }

            IPInterfaceProperties ipProps;
            try
            {
                ipProps = ni.GetIPProperties();
            }
            catch
            {
                continue;
            }

            foreach (UnicastIPAddressInformation ua in ipProps.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask is null)
                    continue;

                byte[] ipBytes = ua.Address.GetAddressBytes();
                byte[] maskBytes = ua.IPv4Mask.GetAddressBytes();
                if (ipBytes.Length != 4 || maskBytes.Length != 4)
                    continue;

                // Compute subnet broadcast IP using bitwise math: broadcast = ip | (~subnetMask).
                uint ipInt = BinaryPrimitives.ReadUInt32BigEndian(ipBytes);
                uint maskInt = BinaryPrimitives.ReadUInt32BigEndian(maskBytes);
                uint broadcastInt = ipInt | ~maskInt;
                byte[] broadcastBytes = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(broadcastBytes, broadcastInt);
                var broadcastIp = new IPAddress(broadcastBytes);

                // Bind a short-lived UdpClient to this specific adapter's IP so Windows routes the packet out that interface.
                try
                {
                    using var client = new UdpClient(new IPEndPoint(ua.Address, 0));
                    client.EnableBroadcast = true;
                    client.Send(beaconData, beaconData.Length, new IPEndPoint(broadcastIp, discoveryPort));
                }
                catch
                {
                    // Skip interfaces where directed broadcast is unavailable.
                }
            }
        }
    }

    /// <summary>
    /// Stops the HTTP listener and UDP beacon, cancels active operations, and releases unmanaged/OS resources.
    /// Part of the standard <see cref="IDisposable"/> pattern.
    /// </summary>
    public void Dispose()
    {
        // Guard against multiple Dispose() calls so cleanup only runs once.
        if (_disposed) return;
        _disposed = true;
        _isListening = false;
        // Signal all background tasks and client handlers to stop, close the socket, and free synchronization primitives.
        _shutdown.Cancel();
        try { _listener?.Stop(); } catch { }
        _shutdown.Dispose();
        _dbLock.Dispose();
    }
}
