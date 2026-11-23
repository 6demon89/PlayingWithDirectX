using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DataGathering.DataContext;

public sealed class HttpSyncServer : IDisposable
{
    public const int HttpPort = 5000;
    public const int DiscoveryPort = 8888;

    private readonly HttpListener _listener = new();
    private readonly DataStorage _storage;
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _udpTask;

    public HttpSyncServer(DataStorage storage)
    {
        _storage = storage;
        _listener.Prefixes.Add($"http://+:{HttpPort}/api/sync/");
    }

    public async Task StartAsync()
    {
        _listener.Start();
        _udpTask = Task.Run(() => RunDiscoveryBeacon(_shutdown.Token));

        Console.WriteLine($"[HTTP Sync] Listening on http://+:{HttpPort}/api/sync/");
        Console.WriteLine($"[HTTP Sync] Database: {_storage.Path}");

        while (!_shutdown.IsCancellationRequested)
        {
            try
            {
                HttpListenerContext context = await _listener.GetContextAsync();
                _ = Task.Run(() => ProcessRequestAsync(context));
            }
            catch (HttpListenerException) when (_shutdown.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException) when (_shutdown.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ProcessRequestAsync(HttpListenerContext context)
    {
        var verifiedIds = new List<long>();

        try
        {
            HttpListenerRequest request = context.Request;
            if (!string.Equals(request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                return;
            }

            using StreamReader reader = new(request.InputStream, request.ContentEncoding);
            string jsonBody = await reader.ReadToEndAsync();
            using JsonDocument document = JsonDocument.Parse(jsonBody);

            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
                await WriteJsonAsync(context, new { status = "invalid", verified_ids = verifiedIds });
                return;
            }

            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                BleAdvertisement telegram = MapTelegram(item);

                if (TryGetInt32(item, new[] { "id", "Id", "ID" }, out int remoteId))
                {
                    BleAdvertisement? existing = await _storage.BLEDataSet
                        .FindAsync(remoteId);
                    if (existing is not null)
                    {
                        verifiedIds.Add(remoteId);
                        continue;
                    }

                    telegram.Id = remoteId;
                }

                await _storage.BLEDataSet.AddAsync(telegram);
                await _storage.SaveChangesAsync();
                verifiedIds.Add(telegram.Id);
            }

            await WriteJsonAsync(context, new { status = "verified", verified_ids = verifiedIds });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[HTTP Sync Error] {ex.Message}");
            context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;
            await WriteJsonAsync(context, new { status = "error", error = ex.Message, verified_ids = verifiedIds });
        }
        finally
        {
            context.Response.Close();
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
        await context.Response.OutputStream.WriteAsync(bytes);
    }

    private static void RunDiscoveryBeacon(CancellationToken cancellationToken)
    {
        using UdpClient udpClient = new();
        udpClient.EnableBroadcast = true;
        var endPoint = new IPEndPoint(IPAddress.Broadcast, DiscoveryPort);
        byte[] beaconData = Encoding.UTF8.GetBytes($"ENOCEAN_PC_SERVER:{HttpPort}");

        Console.WriteLine($"[UDP Beacon] Broadcasting on port {DiscoveryPort}");

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                udpClient.Send(beaconData, beaconData.Length, endPoint);
                cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(3));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Console.WriteLine($"[UDP Beacon Error] {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        if (_listener.IsListening)
            _listener.Stop();
        _listener.Close();
        _shutdown.Dispose();
    }
}
