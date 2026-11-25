using System.Globalization;

namespace DataGathering.WPF.Models;

public readonly record struct LoggedTelegramEntry(
    DateTime ReceivedAt,
    string DeviceAddress,
    int Rssi,
    string Property,
    string Value)
{
    public string TimestampDisplay => ReceivedAt.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    public string RssiDisplay => string.Create(CultureInfo.InvariantCulture, $"{Rssi} dBm");

    public bool Matches(string query)
    {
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

