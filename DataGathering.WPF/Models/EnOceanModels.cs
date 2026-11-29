namespace DataGathering.WPF.Models;

public enum EnOceanSubSection
{
    LiveFeed = 0,
    Charts = 1,
    Senders = 2,
    Dongles = 3,
    Transmit = 4
}

public enum EnOceanChartRange
{
    Last12Hours = 0,
    Last24Hours = 1,
    Today = 2,
    ThisWeek = 3,
    All = 4,
    LiveOnly = 5,
    Custom = 6
}

public static class EnOceanIdNormalizer
{
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        return raw.Replace(" ", string.Empty)
                  .Replace("-", string.Empty)
                  .Replace(":", string.Empty)
                  .Trim()
                  .ToUpperInvariant();
    }

    public static string? NormalizeAlias(string? alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            return null;
        string trimmed = alias.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    public static bool IsValidRadioSenderId(string? raw)
    {
        string normalized = Normalize(raw);
        if (normalized.Length is not (6 or 8 or 12))
            return false;

        bool allZero = true;
        bool allFf = true;
        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            if (!Uri.IsHexDigit(c))
                return false;
            if (c != '0')
                allZero = false;
            if (c != 'F')
                allFf = false;
        }

        return !allZero && !allFf;
    }
}

public sealed record EnOceanSenderConfigRecord(
    string SenderId,
    string? Alias,
    string? EepProfileId,
    bool IsSelected,
    string? Notes,
    DateTime UpdatedAtUtc);

public sealed record SenderAliasSaveResult(
    bool Success,
    string? ErrorMessage = null,
    string? ConflictingSenderId = null);

public sealed record StoredUartChunk(
    int Id,
    string SerialNumber,
    byte[] RawData,
    DateTime ReceivedAtUtc);

public sealed record EnOceanMetricPoint(
    string MetricKey,
    string DisplayName,
    string Unit,
    double Value,
    bool IsDiscrete);

public sealed class EnOceanTelemetrySample
{
    public DateTime TimestampUtc { get; init; }
    public DateTime TimestampLocal { get; init; }
    public double UnixSeconds { get; init; }
    public string SerialNumber { get; init; } = string.Empty;
    public string SenderId { get; init; } = string.Empty;
    public string Direction { get; init; } = "RX";
    public string Protocol { get; init; } = "ESP3";
    public string RorgDisplay { get; init; } = string.Empty;
    public string ProfileId { get; set; } = string.Empty;
    public string ProfileTitle { get; set; } = string.Empty;
    public int? RssiDbm { get; init; }
    public string Summary { get; set; } = string.Empty;
    public string RawFrameHex { get; init; } = string.Empty;
    public bool IsStoredHistory { get; init; }
    public IReadOnlyList<EnOceanMetricPoint> Metrics { get; set; } = Array.Empty<EnOceanMetricPoint>();
}

