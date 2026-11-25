using System.Globalization;
using System.Net;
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

    private readonly HttpListener _listener = new();
    private readonly Func<DataStorage> _storageFactory;
    private readonly DataStorage? _ownedStorage;
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly int _httpPort;
    private readonly int _discoveryPort;
    private readonly string _databasePath;
    private Task? _udpTask;
    private long _totalSyncedTelegrams;
    private bool _disposed;

    public int ConfiguredHttpPort => _httpPort;
    public int ConfiguredDiscoveryPort => _discoveryPort;
    public bool IsListening => _listener.IsListening;
    public long TotalSyncedTelegrams => Interlocked.Read(ref _totalSyncedTelegrams);
    public DateTime? LastSyncUtc { get; private set; }
    public string? LastError { get; private set; }

    public event Action<int, DateTime>? TelegramsSynced;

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
        _listener.Prefixes.Add($"http://{listenHost}:{httpPort}/api/sync/");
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
        _listener.Prefixes.Add($"http://{listenHost}:{httpPort}/api/sync/");
    }

    public Task StartAsync() => StartAsync(CancellationToken.None);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, cancellationToken);
        using var stopReg = linked.Token.Register(() =>
        {
            try
            {
                if (_listener.IsListening)
                    _listener.Stop();
            }
            catch { }
        });

        _listener.Start();
        if (_discoveryPort > 0)
            _udpTask = Task.Run(() => RunDiscoveryBeacon(_httpPort, _discoveryPort, linked.Token), linked.Token);

        Console.WriteLine($"[HTTP Sync] Listening on http://+:{_httpPort}/api/sync/");
        Console.WriteLine($"[HTTP Sync] Database: {_databasePath}");

        while (!linked.Token.IsCancellationRequested)
        {
            try
            {
                HttpListenerContext context = await _listener.GetContextAsync().ConfigureAwait(false);
                _ = Task.Run(() => ProcessRequestAsync(context, linked.Token), linked.Token);
            }
            catch (HttpListenerException) when (linked.Token.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException) when (linked.Token.IsCancellationRequested)
            {
                break;
            }
            catch (HttpListenerException ex)
            {
                LastError = ex.Message;
                if (!_listener.IsListening)
                    throw; // Let hosted supervisor recycle and restart listener cleanly
                await Task.Delay(250, linked.Token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Parses an Android BLE sync JSON payload and persists new advertisements into SQLite safely.
    /// </summary>
    public async Task<AndroidSyncResult> ProcessSyncPayloadAsync(string jsonBody, CancellationToken cancellationToken = default)
    {
        var verifiedIds = new List<long>();
        int insertedCount = 0;

        using JsonDocument document = JsonDocument.Parse(jsonBody);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return new AndroidSyncResult(false, verifiedIds, 0, "Expected JSON array.");

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var parsedItems = new List<(int? RemoteId, BleAdvertisement Entity)>();
            var remoteIds = new HashSet<int>();
            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                BleAdvertisement telegram = MapTelegram(item);
                if (TryGetInt32(item, new[] { "id", "Id", "ID" }, out int remoteId))
                {
                    telegram.Id = remoteId;
                    parsedItems.Add((remoteId, telegram));
                    remoteIds.Add(remoteId);
                }
                else
                {
                    parsedItems.Add((null, telegram));
                }
            }

            if (parsedItems.Count > 0)
            {
                const int maxRetries = 4;
                for (int attempt = 1; attempt <= maxRetries; attempt++)
                {
                    try
                    {
                        DataStorage storage = _storageFactory();
                        bool disposeStorage = !ReferenceEquals(storage, _ownedStorage);
                        try
                        {
                            var existingIds = remoteIds.Count > 0
                                ? new HashSet<int>(await storage.BLEDataSet
                                    .Where(b => remoteIds.Contains(b.Id))
                                    .Select(b => b.Id)
                                    .ToListAsync(cancellationToken)
                                    .ConfigureAwait(false))
                                : new HashSet<int>();

                            var toInsert = new List<BleAdvertisement>(parsedItems.Count);
                            var seenInBatch = new HashSet<int>();
                            verifiedIds.Clear();

                            foreach (var (remoteId, entity) in parsedItems)
                            {
                                if (remoteId.HasValue)
                                {
                                    if (existingIds.Contains(remoteId.Value) || !seenInBatch.Add(remoteId.Value))
                                    {
                                        verifiedIds.Add(remoteId.Value);
                                        continue;
                                    }
                                }
                                toInsert.Add(entity);
                            }

                            if (toInsert.Count > 0)
                            {
                                await storage.BLEDataSet.AddRangeAsync(toInsert, cancellationToken).ConfigureAwait(false);
                                await storage.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                                storage.ChangeTracker.Clear();
                                foreach (var inserted in toInsert)
                                    verifiedIds.Add(inserted.Id);
                                insertedCount = toInsert.Count;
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
        }

        return new AndroidSyncResult(true, verifiedIds, insertedCount);
    }

    private async Task ProcessRequestAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        try
        {
            HttpListenerRequest request = context.Request;
            if (!string.Equals(request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                return;
            }

            if (request.ContentLength64 > MaxRequestBodyBytes)
            {
                context.Response.StatusCode = (int)HttpStatusCode.RequestEntityTooLarge;
                return;
            }

            using StreamReader reader = new(request.InputStream, request.ContentEncoding);
            string jsonBody = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

            var result = await ProcessSyncPayloadAsync(jsonBody, cancellationToken).ConfigureAwait(false);
            if (!result.IsValid)
            {
                context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
                await WriteJsonAsync(context, new { status = "invalid", verified_ids = result.VerifiedIds }).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(context, new { status = "verified", verified_ids = result.VerifiedIds }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Console.WriteLine($"[HTTP Sync Error] {ex.Message}");
            context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;
            await WriteJsonAsync(context, new { status = "error", error = ex.Message, verified_ids = Array.Empty<long>() }).ConfigureAwait(false);
        }
        finally
        {
            try { context.Response.Close(); } catch { }
        }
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
            telegram.RecievedAt = receivedAt;
        }

        telegram.DeviceAddress = GetString(item, new[] { "deviceAddress", "device_address", "DeviceAddress" });

        if (TryGetInt32(item, new[] { "rssi", "Rssi", "RSSI" }, out int rssi))
            telegram.Rssi = rssi;

        telegram.ManufacturerDataHex = GetString(item,
            new[] { "manufacturerDataHex", "manufacturer_data_hex", "ManufacturerDataHex", "manufacturerData", "manufacturer_data" });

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

        telegram.ManufacturerDataHex ??= telegram.AdvertisementData is null
            ? null
            : Convert.ToHexString(telegram.AdvertisementData);

        return telegram;
    }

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

    private static string? GetString(JsonElement item, string[] names)
        => TryGetProperty(item, names, out JsonElement element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static async Task WriteJsonAsync(HttpListenerContext context, object value)
    {
        string json = JsonSerializer.Serialize(value);
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    private static void RunDiscoveryBeacon(int httpPort, int discoveryPort, CancellationToken cancellationToken)
    {
        using UdpClient udpClient = new();
        udpClient.EnableBroadcast = true;
        var endPoint = new IPEndPoint(IPAddress.Broadcast, discoveryPort);
        byte[] beaconData = Encoding.UTF8.GetBytes($"ENOCEAN_PC_SERVER:{httpPort}");

        Console.WriteLine($"[UDP Beacon] Broadcasting on port {discoveryPort}");

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                udpClient.Send(beaconData, beaconData.Length, endPoint);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Console.WriteLine($"[UDP Beacon Error] {ex.Message}");
            }

            if (cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(3)))
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdown.Cancel();
        try
        {
            if (_listener.IsListening)
                _listener.Stop();
        }
        catch { }
        try { _listener.Close(); } catch { }
        _shutdown.Dispose();
        _dbLock.Dispose();
    }
}
