using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DataGathering.DataContext;

public sealed record AndroidSyncResult(bool IsValid, IReadOnlyList<long> VerifiedIds, int InsertedCount, string? Error = null);

public sealed class HttpSyncServer : IDisposable
{
    public const int DefaultHttpPort = 5000;
    public const int DefaultDiscoveryPort = 8888;
    public const int HttpPort = DefaultHttpPort;
    public const int DiscoveryPort = DefaultDiscoveryPort;
    public const int MaxRequestBodyBytes = 16 * 1024 * 1024;
    private const int MaxHeaderBytes = 64 * 1024;

    private readonly Func<DataStorage> _storageFactory;
    private readonly DataStorage? _ownedStorage;
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly IPAddress _bindAddress;
    private readonly string _listenHostDisplay;
    private readonly int _httpPort;
    private readonly int _discoveryPort;
    private readonly string _databasePath;
    private TcpListener? _listener;
    private Task? _udpTask;
    private long _totalSyncedTelegrams;
    private volatile bool _isListening;
    private bool _disposed;

    public int ConfiguredHttpPort => _httpPort;
    public int ConfiguredDiscoveryPort => _discoveryPort;
    public int BoundHttpPort { get; private set; }
    public bool IsListening => _isListening;
    public long TotalSyncedTelegrams => Interlocked.Read(ref _totalSyncedTelegrams);
    public DateTime? LastSyncUtc { get; private set; }
    public string? LastError { get; private set; }

    public event Action<int, DateTime>? TelegramsSynced;
    public event Action<IReadOnlyList<BleAdvertisement>>? AdvertisementsPersisted;

    public HttpSyncServer(
        DataStorage storage,
        int httpPort = DefaultHttpPort,
        int discoveryPort = DefaultDiscoveryPort,
        string? listenHost = "+")
    {
        ArgumentNullException.ThrowIfNull(storage);
        _ownedStorage = storage;
        _databasePath = storage.Path;
        _storageFactory = () => storage;
        _httpPort = httpPort;
        _discoveryPort = discoveryPort;
        _listenHostDisplay = string.IsNullOrWhiteSpace(listenHost) ? "+" : listenHost.Trim();
        _bindAddress = ResolveBindAddress(listenHost);
        BoundHttpPort = httpPort;
    }

    public HttpSyncServer(
        Func<DataStorage> storageFactory,
        string databasePath,
        int httpPort = DefaultHttpPort,
        int discoveryPort = DefaultDiscoveryPort,
        string? listenHost = "+")
    {
        _storageFactory = storageFactory ?? throw new ArgumentNullException(nameof(storageFactory));
        _databasePath = databasePath;
        _httpPort = httpPort;
        _discoveryPort = discoveryPort;
        _listenHostDisplay = string.IsNullOrWhiteSpace(listenHost) ? "+" : listenHost.Trim();
        _bindAddress = ResolveBindAddress(listenHost);
        BoundHttpPort = httpPort;
    }

    public Task StartAsync() => StartAsync(CancellationToken.None);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var listener = new TcpListener(_bindAddress, _httpPort);
        if (_bindAddress.Equals(IPAddress.IPv6Any))
            listener.Server.DualMode = true;
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listener = listener;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, cancellationToken);
        using var stopReg = linked.Token.Register(() =>
        {
            _isListening = false;
            try { listener.Stop(); } catch { }
        });

        try
        {
            listener.Start();
            BoundHttpPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _isListening = true;

            if (_discoveryPort > 0)
                _udpTask = Task.Run(() => RunDiscoveryBeacon(BoundHttpPort, _discoveryPort, linked.Token), linked.Token);

            Console.WriteLine($"[HTTP Sync] Listening on http://{_listenHostDisplay}:{BoundHttpPort}/api/sync/");
            Console.WriteLine($"[HTTP Sync] Database: {_databasePath}");

            while (!linked.Token.IsCancellationRequested)
            {
                try
                {
                    TcpClient client = await listener.AcceptTcpClientAsync(linked.Token).ConfigureAwait(false);
                    _ = Task.Run(() => ProcessClientAsync(client, linked.Token), linked.Token);
                }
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
            _isListening = false;
            try { listener.Stop(); } catch { }
            if (ReferenceEquals(_listener, listener))
                _listener = null;
        }
    }

    /// <summary>
    /// Parses an Android BLE sync JSON payload and persists new advertisements into SQLite safely.
    /// </summary>
    public async Task<AndroidSyncResult> ProcessSyncPayloadAsync(string jsonBody, CancellationToken cancellationToken = default)
    {
        var verifiedIds = new List<long>();
        int insertedCount = 0;
        List<BleAdvertisement>? persistedEntities = null;

        using JsonDocument document = JsonDocument.Parse(jsonBody);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return new AndroidSyncResult(false, verifiedIds, 0, "Expected JSON array.");

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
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

            if (parsedItems.Count > 0)
            {
                DateTime minTs = parsedItems[0].Entity.RecievedAt;
                DateTime maxTs = parsedItems[0].Entity.RecievedAt;
                for (int i = 1; i < parsedItems.Count; i++)
                {
                    DateTime ts = parsedItems[i].Entity.RecievedAt;
                    if (ts < minTs) minTs = ts;
                    if (ts > maxTs) maxTs = ts;
                }

                DateTime windowStart = minTs > DateTime.MinValue.AddSeconds(1) ? minTs.AddSeconds(-1) : DateTime.MinValue;
                DateTime windowEnd = maxTs < DateTime.MaxValue.AddSeconds(-1) ? maxTs.AddSeconds(1) : DateTime.MaxValue;

                const int maxRetries = 4;
                for (int attempt = 1; attempt <= maxRetries; attempt++)
                {
                    try
                    {
                        DataStorage storage = _storageFactory();
                        bool disposeStorage = !ReferenceEquals(storage, _ownedStorage);
                        try
                        {
                            var existingRows = await storage.BLEDataSet
                                .Where(b => b.RecievedAt >= windowStart && b.RecievedAt <= windowEnd)
                                .Select(b => new { b.DeviceAddress, b.RecievedAt, b.ManufacturerDataHex })
                                .ToListAsync(cancellationToken)
                                .ConfigureAwait(false);

                            var existingKeys = new HashSet<string>(existingRows.Count, StringComparer.Ordinal);
                            foreach (var row in existingRows)
                            {
                                existingKeys.Add(BuildDedupKey(row.DeviceAddress, row.RecievedAt, row.ManufacturerDataHex));
                            }

                            var toInsert = new List<(long? RemoteId, BleAdvertisement Entity)>(parsedItems.Count);
                            var seenKeysInBatch = new HashSet<string>(StringComparer.Ordinal);
                            var seenRemoteIdsInBatch = new HashSet<long>();
                            verifiedIds.Clear();

                            foreach (var (remoteId, entity, dedupKey) in parsedItems)
                            {
                                if (remoteId.HasValue && !seenRemoteIdsInBatch.Add(remoteId.Value))
                                {
                                    verifiedIds.Add(remoteId.Value);
                                    continue;
                                }

                                if (existingKeys.Contains(dedupKey) || !seenKeysInBatch.Add(dedupKey))
                                {
                                    if (remoteId.HasValue)
                                        verifiedIds.Add(remoteId.Value);
                                    continue;
                                }

                                toInsert.Add((remoteId, entity));
                            }

                            if (toInsert.Count > 0)
                            {
                                await storage.BLEDataSet.AddRangeAsync(toInsert.Select(x => x.Entity), cancellationToken).ConfigureAwait(false);
                                await storage.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                                foreach (var (remoteId, entity) in toInsert)
                                    verifiedIds.Add(remoteId ?? entity.Id);
                                insertedCount = toInsert.Count;
                                persistedEntities = toInsert.Select(x => x.Entity).ToList();
                                storage.ChangeTracker.Clear();
                            }
                            break;
                        }
                        finally
                        {
                            if (disposeStorage)
                                storage.Dispose();
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch when (attempt < maxRetries)
                    {
                        await Task.Delay(attempt * 150, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        finally
        {
            _dbLock.Release();
        }

        if (insertedCount > 0)
        {
            Interlocked.Add(ref _totalSyncedTelegrams, insertedCount);
            DateTime now = DateTime.UtcNow;
            LastSyncUtc = now;
            LastError = null;
            TelegramsSynced?.Invoke(insertedCount, now);
            if (persistedEntities is { Count: > 0 })
                AdvertisementsPersisted?.Invoke(persistedEntities);
        }

        return new AndroidSyncResult(true, verifiedIds, insertedCount);
    }

    private async Task ProcessClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 30_000;
                client.SendTimeout = 30_000;

                await using NetworkStream stream = client.GetStream();

                var headerRead = await ReadHttpHeadersAsync(stream, cancellationToken).ConfigureAwait(false);
                if (headerRead is null)
                    return;

                var (headerText, bodyPrefix) = headerRead.Value;
                if (!TryParseRequest(headerText, out string method, out string path, out var headers))
                {
                    await WriteStatusResponseAsync(stream, 400, "Bad Request", cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (!IsSyncRoute(path))
                {
                    await WriteStatusResponseAsync(stream, 404, "Not Found", cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteStatusResponseAsync(stream, 405, "Method Not Allowed", cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (headers.TryGetValue("Expect", out string? expect) &&
                    expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    await stream.WriteAsync(cont, cancellationToken).ConfigureAwait(false);
                }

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
                        bodyBytes = bodyPrefix;
                    }
                }
                catch (PayloadTooLargeException)
                {
                    await WriteStatusResponseAsync(stream, 413, "Payload Too Large", cancellationToken).ConfigureAwait(false);
                    return;
                }

                Encoding encoding = ResolveEncoding(headers.GetValueOrDefault("Content-Type"));
                string jsonBody = encoding.GetString(bodyBytes);

                try
                {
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
                    LastError = ex.Message;
                    Console.WriteLine($"[HTTP Sync Error] {ex.Message}");
                    await WriteJsonResponseAsync(stream, 500, "Internal Server Error",
                        new { status = "error", error = ex.Message, verified_ids = Array.Empty<long>() }, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Console.WriteLine($"[HTTP Sync Error] {ex.Message}");
        }
    }

    private sealed class PayloadTooLargeException : Exception { }

    private static async Task<(string HeaderText, byte[] BodyPrefix)?> ReadHttpHeadersAsync(
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream(4096);

        while (ms.Length < MaxHeaderBytes)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, MaxHeaderBytes - (int)ms.Length)), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                return null;

            ms.Write(buffer, 0, read);
            byte[] current = ms.GetBuffer();
            int total = (int)ms.Length;
            int headerEnd = FindHeaderTerminator(current.AsSpan(0, total));
            if (headerEnd >= 0)
            {
                string headerText = Encoding.ASCII.GetString(current, 0, headerEnd);
                int bodyStart = headerEnd + 4;
                byte[] prefix = total > bodyStart
                    ? current.AsSpan(bodyStart, total - bodyStart).ToArray()
                    : Array.Empty<byte>();
                return (headerText, prefix);
            }
        }

        return null;
    }

    private static int FindHeaderTerminator(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i <= span.Length - 4; i++)
        {
            if (span[i] == '\r' && span[i + 1] == '\n' && span[i + 2] == '\r' && span[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static bool TryParseRequest(
        string headerText,
        out string method,
        out string path,
        out Dictionary<string, string> headers)
    {
        method = string.Empty;
        path = string.Empty;
        headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0)
            return false;

        string[] requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 2)
            return false;

        method = requestLine[0];
        string target = requestLine[1];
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
            int qIdx = target.IndexOf('?');
            path = qIdx >= 0 ? target[..qIdx] : target;
        }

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

    private static bool IsSyncRoute(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string trimmed = path.TrimEnd('/');
        return string.Equals(trimmed, "/api/sync", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<byte[]> ReadFixedBodyAsync(
        NetworkStream stream,
        byte[] prefix,
        int contentLength,
        CancellationToken cancellationToken)
    {
        if (contentLength == 0)
            return Array.Empty<byte>();

        var result = new byte[contentLength];
        int copied = Math.Min(prefix.Length, contentLength);
        if (copied > 0)
            Buffer.BlockCopy(prefix, 0, result, 0, copied);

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

    private static async Task<byte[]> ReadChunkedBodyAsync(
        NetworkStream stream,
        byte[] prefix,
        CancellationToken cancellationToken)
    {
        var reader = new BufferedStreamReader(stream, prefix);
        using var output = new MemoryStream();

        while (true)
        {
            string sizeLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            int semi = sizeLine.IndexOf(';');
            if (semi >= 0)
                sizeLine = sizeLine[..semi];

            if (!int.TryParse(sizeLine.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int chunkSize) || chunkSize < 0)
                throw new InvalidDataException($"Invalid HTTP chunk size '{sizeLine}'.");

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

            if (output.Length + chunkSize > MaxRequestBodyBytes)
                throw new PayloadTooLargeException();

            await reader.ReadExactIntoAsync(output, chunkSize, cancellationToken).ConfigureAwait(false);
            await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false); // CRLF after chunk
        }

        return output.ToArray();
    }

    private sealed class BufferedStreamReader
    {
        private readonly NetworkStream _stream;
        private readonly byte[] _ioBuffer = new byte[8192];
        private byte[] _pending;
        private int _offset;
        private int _count;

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

        public async Task<string> ReadLineAsync(CancellationToken ct)
        {
            using var line = new MemoryStream(64);
            while (true)
            {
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
                        int trimLen = arr.Length > 0 && arr[^1] == (byte)'\r' ? arr.Length - 1 : arr.Length;
                        return Encoding.ASCII.GetString(arr, 0, trimLen);
                    }
                }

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

        public async Task ReadExactIntoAsync(Stream destination, int length, CancellationToken ct)
        {
            int remaining = length;
            if (_count > 0)
            {
                int take = Math.Min(_count, remaining);
                destination.Write(_pending, _offset, take);
                _offset += take;
                _count -= take;
                remaining -= take;
            }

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

    private static Encoding ResolveEncoding(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return Encoding.UTF8;

        int idx = contentType.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            string charset = contentType[(idx + 8)..].Split(';')[0].Trim().Trim('"');
            try { return Encoding.GetEncoding(charset); } catch { }
        }

        return Encoding.UTF8;
    }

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

    private static async Task WriteJsonResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reasonPhrase,
        object value,
        CancellationToken cancellationToken)
    {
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

    private static IPAddress ResolveBindAddress(string? listenHost)
    {
        if (string.IsNullOrWhiteSpace(listenHost))
            return IPAddress.Any;

        string host = listenHost.Trim();
        if (host is "+" or "*" or "0.0.0.0")
            return IPAddress.Any;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1")
            return IPAddress.Loopback;
        if (host == "::1")
            return IPAddress.IPv6Loopback;
        if (host == "::")
            return IPAddress.IPv6Any;

        return IPAddress.TryParse(host, out IPAddress? ip) ? ip : IPAddress.Any;
    }

    private static BleAdvertisement MapTelegram(JsonElement item)
    {
        var telegram = new BleAdvertisement
        {
            RecievedAt = DateTime.Now
        };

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

        telegram.DeviceAddress = GetString(item, new[] { "deviceAddress", "device_address", "DeviceAddress" })?.Trim();

        if (TryGetInt32(item, new[] { "rssi", "Rssi", "RSSI" }, out int rssi))
            telegram.Rssi = rssi;

        telegram.ManufacturerDataHex = GetString(item,
            new[]
            {
                "manufacturerDataHex", "manufacturer_data_hex", "ManufacturerDataHex",
                "rawPayloadHex", "raw_payload_hex", "RawPayloadHex",
                "manufacturerData", "manufacturer_data"
            });

        if (TryGetProperty(item, new[] { "advertisementData", "advertisement_data", "AdvertisementData", "data" }, out JsonElement dataElement))
        {
            if (dataElement.ValueKind == JsonValueKind.Array)
            {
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
                telegram.ManufacturerDataHex ??= hex;
            }
        }

        if ((telegram.AdvertisementData is null || telegram.AdvertisementData.Length == 0)
            && !string.IsNullOrWhiteSpace(telegram.ManufacturerDataHex))
        {
            telegram.AdvertisementData = ParseBytes(telegram.ManufacturerDataHex);
        }

        if (telegram.AdvertisementData is { Length: > 0 })
        {
            telegram.ManufacturerDataHex = Convert.ToHexString(telegram.AdvertisementData);
        }

        return telegram;
    }

    private static string BuildDedupKey(BleAdvertisement entity)
        => BuildDedupKey(entity.DeviceAddress, entity.RecievedAt, entity.ManufacturerDataHex);

    private static string BuildDedupKey(string? deviceAddress, DateTime receivedAt, string? manufacturerDataHex)
        => $"{(deviceAddress ?? string.Empty).Trim().ToUpperInvariant()}|{receivedAt.Ticks}|{(manufacturerDataHex ?? string.Empty).Trim().ToUpperInvariant()}";

    private static byte[]? ParseBytes(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string text = value.Replace("-", string.Empty).Replace(" ", string.Empty);

        if (text.Length % 2 != 0)
            return null;

        try
        {
            if (text.All(Uri.IsHexDigit))
                return Convert.FromHexString(text);
        }
        catch (FormatException)
        {
        }

        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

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

    private static string? GetString(JsonElement item, string[] names)
        => TryGetProperty(item, names, out JsonElement element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static void RunDiscoveryBeacon(int httpPort, int discoveryPort, CancellationToken cancellationToken)
    {
        using UdpClient udpClient = new();
        udpClient.EnableBroadcast = true;
        var globalBroadcastEndPoint = new IPEndPoint(IPAddress.Broadcast, discoveryPort);
        byte[] beaconData = Encoding.UTF8.GetBytes($"ENOCEAN_PC_SERVER:{httpPort}");

        Console.WriteLine($"[UDP Beacon] Broadcasting on port {discoveryPort}");

        while (!cancellationToken.IsCancellationRequested)
        {
            BroadcastOnActiveInterfaces(beaconData, discoveryPort, cancellationToken);

            try
            {
                udpClient.Send(beaconData, beaconData.Length, globalBroadcastEndPoint);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Console.WriteLine($"[UDP Beacon Error] {ex.Message}");
            }

            if (cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(3)))
                break;
        }
    }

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

                uint ipInt = BinaryPrimitives.ReadUInt32BigEndian(ipBytes);
                uint maskInt = BinaryPrimitives.ReadUInt32BigEndian(maskBytes);
                uint broadcastInt = ipInt | ~maskInt;
                byte[] broadcastBytes = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(broadcastBytes, broadcastInt);
                var broadcastIp = new IPAddress(broadcastBytes);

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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _isListening = false;
        _shutdown.Cancel();
        try { _listener?.Stop(); } catch { }
        _shutdown.Dispose();
        _dbLock.Dispose();
    }
}
