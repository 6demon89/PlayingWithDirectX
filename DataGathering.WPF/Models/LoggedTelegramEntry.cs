// ============================================================================
// File: LoggedTelegramEntry.cs
// Purpose: Represents one decoded field row in the BLE Telegram Log table
//          (e.g., a single Temperature, Humidity, or Security entry) along with
//          fast display formatting (cached RSSI strings) and zero-allocation
//          search/category filtering helpers.
// ============================================================================

using System.Globalization;

namespace DataGathering.WPF.Models;

/// <summary>
/// Immutable row model representing a single decoded property from a BLE sensor telegram.
/// C# syntax note: <c>public readonly record struct</c> creates an immutable, compact value
/// type with positional constructor properties declared in parentheses.
/// </summary>
/// <param name="ReceivedAt">Timestamp when the BLE telegram arrived.</param>
/// <param name="DeviceAddress">Bluetooth device/MAC address of the sending sensor.</param>
/// <param name="Rssi">Received Signal Strength Indicator in dBm (e.g., -72).</param>
/// <param name="Property">Decoded field name (e.g., "TEMPERATURE", "HUMIDITY", "VOLTAGE").</param>
/// <param name="Value">Formatted measurement or status value (e.g., "22.4 °C").</param>
public readonly record struct LoggedTelegramEntry(
    DateTime ReceivedAt,
    string DeviceAddress,
    int Rssi,
    string Property,
    string Value)
{
    /// <summary>Lowest RSSI dBm value stored in the pre-built display string cache.</summary>
    private const int MinCachedRssi = -128;

    /// <summary>Highest RSSI dBm value stored in the pre-built display string cache.</summary>
    private const int MaxCachedRssi = 0;

    /// <summary>
    /// Pre-formatted lookup table of strings from "-128 dBm" to "0 dBm" so the DataGrid
    /// does not allocate new string objects every time a row scrolls into view.
    /// </summary>
    private static readonly string[] CachedRssiStrings = CreateRssiCache();

    /// <summary>
    /// Builds the static RSSI string lookup table once at application startup.
    /// </summary>
    /// <returns>An array of 129 formatted strings covering -128 dBm through 0 dBm.</returns>
    private static string[] CreateRssiCache()
    {
        // Allocate an array sized for every integer between MinCachedRssi and MaxCachedRssi inclusive.
        var cache = new string[MaxCachedRssi - MinCachedRssi + 1];

        // Fill each slot with its formatted dBm string using invariant formatting (consistent "." and digits).
        for (int i = 0; i < cache.Length; i++)
        {
            int dbm = MinCachedRssi + i;
            cache[i] = string.Create(CultureInfo.InvariantCulture, $"{dbm} dBm");
        }

        // Return the completed lookup table.
        return cache;
    }

    /// <summary>
    /// Gets the formatted timestamp text shown in the log table ("yyyy-MM-dd HH:mm:ss.fff").
    /// </summary>
    public string TimestampDisplay => ReceivedAt.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    /// <summary>
    /// Gets the formatted signal strength text (e.g., "-65 dBm").
    /// Uses <see cref="CachedRssiStrings"/> when <see cref="Rssi"/> falls in [-128, 0] to avoid allocations,
    /// falling back to on-demand formatting for out-of-range values.
    /// C# syntax note: <c>is &gt;= ... and &lt;= ...</c> is a C# relational pattern check.
    /// </summary>
    public string RssiDisplay => Rssi is >= MinCachedRssi and <= MaxCachedRssi
        ? CachedRssiStrings[Rssi - MinCachedRssi]
        : string.Create(CultureInfo.InvariantCulture, $"{Rssi} dBm");

    /// <summary>
    /// Checks whether this row belongs to the user-selected log category filter
    /// (such as "Temperature", "Humidity", "Power", or "Security").
    /// </summary>
    /// <param name="category">Category filter name from the UI, or <c>null</c> / "All" to allow any row.</param>
    /// <returns><c>true</c> if the row matches the category; otherwise <c>false</c>.</returns>
    public bool MatchesCategory(string? category)
    {
        // Empty category or "All"/"All Fields" means no category restriction is active.
        if (string.IsNullOrEmpty(category)
            || string.Equals(category, "All", StringComparison.Ordinal)
            || string.Equals(category, "All Fields", StringComparison.Ordinal))
        {
            return true;
        }

        // Map each UI category name to the exact decoded Property identifiers it includes.
        // C# syntax note: "category switch { ... }" is a switch expression returning a bool;
        // "_" is the fallback wildcard arm when an unrecognized category is passed.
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

    /// <summary>
    /// Checks whether this row satisfies both the category filter and a case-insensitive text search query.
    /// </summary>
    /// <param name="query">Free-text search term typed by the user (matched against property, value, address, or timestamp).</param>
    /// <param name="category">Optional category filter name.</param>
    /// <returns><c>true</c> if the row matches both filters; otherwise <c>false</c>.</returns>
    public bool Matches(string query, string? category = null)
    {
        // Fail fast if the row does not belong to the selected category.
        if (!MatchesCategory(category))
            return false;

        // If the user hasn't entered any search text, the category match alone is sufficient.
        if (string.IsNullOrWhiteSpace(query))
            return true;

        // Check the three string fields first with case-insensitive ordinal comparison.
        if (Property.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Value.Contains(query, StringComparison.OrdinalIgnoreCase)
            || DeviceAddress.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Finally check if the search text appears inside the formatted timestamp.
        // C# syntax note: "stackalloc char[23]" allocates a tiny 23-char buffer on the CPU stack
        // (zero heap garbage!) to format "yyyy-MM-dd HH:mm:ss.fff" and search within it.
        Span<char> timestampBuffer = stackalloc char[23];
        return ReceivedAt.TryFormat(timestampBuffer, out int written, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
            && timestampBuffer[..written].Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
