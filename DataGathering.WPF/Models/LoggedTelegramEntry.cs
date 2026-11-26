using System.Globalization;

namespace DataGathering.WPF.Models;

public readonly record struct LoggedTelegramEntry(
    DateTime ReceivedAt,
    string DeviceAddress,
    int Rssi,
    string Property,
    string Value)
{
    private const int MinCachedRssi = -128;
    private const int MaxCachedRssi = 0;
    private static readonly string[] CachedRssiStrings = CreateRssiCache();

    private static string[] CreateRssiCache()
    {
        var cache = new string[MaxCachedRssi - MinCachedRssi + 1];
        for (int i = 0; i < cache.Length; i++)
        {
            int dbm = MinCachedRssi + i;
            cache[i] = string.Create(CultureInfo.InvariantCulture, $"{dbm} dBm");
        }
        return cache;
    }

    public string TimestampDisplay => ReceivedAt.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    public string RssiDisplay => Rssi is >= MinCachedRssi and <= MaxCachedRssi
        ? CachedRssiStrings[Rssi - MinCachedRssi]
        : string.Create(CultureInfo.InvariantCulture, $"{Rssi} dBm");

    public bool MatchesCategory(string? category)
    {
        if (string.IsNullOrEmpty(category)
            || string.Equals(category, "All", StringComparison.Ordinal)
            || string.Equals(category, "All Fields", StringComparison.Ordinal))
        {
            return true;
        }

        return category switch
        {
            "Temperature" => string.Equals(Property, "TEMPERATURE", StringComparison.Ordinal),
            "Humidity" => string.Equals(Property, "HUMIDITY", StringComparison.Ordinal),
            "Illumination" or "Light" => string.Equals(Property, "ILLUMINATION_CELL", StringComparison.Ordinal)
                                         || string.Equals(Property, "ILLUMINATION_SENSOR", StringComparison.Ordinal),
            "Power" => string.Equals(Property, "VOLTAGE", StringComparison.Ordinal)
                       || string.Equals(Property, "ENERGY_LEVEL", StringComparison.Ordinal),
            "Motion & Magnet" => string.Equals(Property, "ACCELERATION", StringComparison.Ordinal)
                                 || string.Equals(Property, "MAGNET", StringComparison.Ordinal),
            "Security" => string.Equals(Property, "Sequence Counter", StringComparison.Ordinal)
                          || string.Equals(Property, "Security Signature", StringComparison.Ordinal),
            _ => true
        };
    }

    public bool Matches(string query, string? category = null)
    {
        if (!MatchesCategory(category))
            return false;

        if (string.IsNullOrWhiteSpace(query))
            return true;

        if (Property.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Value.Contains(query, StringComparison.OrdinalIgnoreCase)
            || DeviceAddress.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        Span<char> timestampBuffer = stackalloc char[23];
        return ReceivedAt.TryFormat(timestampBuffer, out int written, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
            && timestampBuffer[..written].Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
