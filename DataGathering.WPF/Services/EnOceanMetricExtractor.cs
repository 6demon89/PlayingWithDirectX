// =============================================================================
// File: EnOceanMetricExtractor.cs
// Layer: WPF Services (EnOcean Metric Extraction & Chart Axis Factory)
// Purpose:
//   Converts decoded EnOcean EEP field lists (both local UARTLib EepFieldValue
//   and named-pipe EepFieldDto) into normalized EnOceanMetricPoint values for
//   plotting, maps discrete text states (like "Closed"/"Open") to 0/1/2 numbers,
//   determines metric display order, and builds the matching chart Y-axis.
// =============================================================================

using System.Globalization;
using DataGathering.Charts;
using DataGathering.Charts.Axes;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using UARTLib;

namespace DataGathering.WPF.Services;

/// <summary>
/// Extracts plottable numeric and discrete state metrics from decoded EnOcean EEP / ESP3 telegram fields.
/// </summary>
public static class EnOceanMetricExtractor
{
    /// <summary>
    /// Metadata and protocol-control field names that should not become chartable sensor metrics
    /// (for example, raw hex frames, packet headers, or teach-in flags).
    /// </summary>
    private static readonly HashSet<string> IgnoredFieldNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "PacketType",
        "Data",
        "OptionalData",
        "Payload",
        "Status",
        "RORG",
        "Raw Byte",
        "Command ID",
        "Request Code",
        "Manufacturer ID",
        "Channels",
        "Learn Button",
        "Teach-In Type",
        "EEP Profile",
        "Communication",
        "Response Expected",
        "Energy Bow",
        "Command",
        "Channel",
        "Acceleration"
    };

    /// <summary>
    /// Preferred sort order for metric tabs/charts so common environmental values appear first and RSSI appears last.
    /// </summary>
    private static readonly Dictionary<string, int> MetricOrder = new(StringComparer.OrdinalIgnoreCase)
    {
        ["temperature"] = 0,
        ["humidity"] = 1,
        ["illumination"] = 2,
        ["co2"] = 3,
        ["supply voltage"] = 4,
        ["power"] = 5,
        ["energy"] = 6,
        ["current"] = 7,
        ["valve position"] = 8,
        ["output level"] = 9,
        ["setpoint"] = 10,
        ["blind position"] = 11,
        ["slat angle"] = 12,
        ["contact"] = 13,
        ["magnet"] = 14,
        ["occupancy"] = 15,
        ["rocker action"] = 16,
        ["switch state"] = 17,
        ["window handle"] = 18,
        ["key card"] = 19,
        ["rssi"] = 100
    };

    /// <summary>
    /// Extracts unique plottable metrics from local <see cref="EepFieldValue"/> fields plus an optional RSSI value.
    /// </summary>
    /// <param name="fields">Decoded EEP fields produced by <c>UARTLib</c>.</param>
    /// <param name="rssiDbm">Optional signal strength in dBm (<c>int?</c> means nullable integer).</param>
    /// <returns>An ordered list of unique <see cref="EnOceanMetricPoint"/> items.</returns>
    public static IReadOnlyList<EnOceanMetricPoint> Extract(
        IReadOnlyList<EepFieldValue> fields,
        int? rssiDbm)
    {
        // Pre-allocate space for all fields plus an extra slot for RSSI.
        var points = new List<EnOceanMetricPoint>(fields.Count + 1);
        // Track seen metric keys (case-insensitive) so duplicate fields in one telegram are ignored.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Convert each decoded EEP field into a metric point if it is numeric or a known discrete state.
        for (int i = 0; i < fields.Count; i++)
        {
            EepFieldValue field = fields[i];
            if (TryCreateMetric(field.Name, field.Value, field.Unit, field.NumericValue, out var point)
                && seen.Add(point.MetricKey))
            {
                points.Add(point);
            }
        }

        // Append RSSI (signal strength) as its own continuous metric if available and not already added.
        if (rssiDbm.HasValue && seen.Add("rssi"))
            points.Add(new EnOceanMetricPoint("rssi", "RSSI", "dBm", rssiDbm.Value, IsDiscrete: false));

        return points;
    }

    /// <summary>
    /// Extracts unique plottable metrics from IPC <see cref="EepFieldDto"/> fields received over the named pipe from the core service.
    /// </summary>
    /// <param name="fields">Decoded EEP field DTOs sent by the background service.</param>
    /// <param name="rssiDbm">Optional signal strength in dBm.</param>
    /// <returns>An ordered list of unique <see cref="EnOceanMetricPoint"/> items.</returns>
    public static IReadOnlyList<EnOceanMetricPoint> Extract(
        IReadOnlyList<EepFieldDto> fields,
        int? rssiDbm)
    {
        // Pre-size lists and track unique metric keys per telegram.
        var points = new List<EnOceanMetricPoint>(fields.Count + 1);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Convert each DTO field into a chartable EnOceanMetricPoint.
        for (int i = 0; i < fields.Count; i++)
        {
            EepFieldDto field = fields[i];
            if (TryCreateMetric(field.Name, field.Value, field.Unit, field.NumericValue, out var point)
                && seen.Add(point.MetricKey))
            {
                points.Add(point);
            }
        }

        // Add RSSI if present in the telegram metadata.
        if (rssiDbm.HasValue && seen.Add("rssi"))
            points.Add(new EnOceanMetricPoint("rssi", "RSSI", "dBm", rssiDbm.Value, IsDiscrete: false));

        return points;
    }

    /// <summary>
    /// Returns the UI sort priority for a given metric key (lower numbers appear earlier; unknown metrics default to <c>50</c>).
    /// </summary>
    /// <param name="metricKey">Lowercase metric identifier (such as <c>"temperature"</c> or <c>"rssi"</c>).</param>
    /// <returns>An integer sort rank.</returns>
    public static int GetSortOrder(string metricKey) =>
        MetricOrder.TryGetValue(metricKey, out int order) ? order : 50;

    /// <summary>
    /// Creates the appropriate <see cref="IAxisPreprocessor"/> (axis formatter and range scaler) for a chart metric.
    /// </summary>
    /// <param name="metricKey">Normalized lowercase metric key.</param>
    /// <param name="displayName">Human-readable axis label.</param>
    /// <param name="unit">Unit string (such as <c>"°C"</c> or <c>"ppm"</c>).</param>
    /// <param name="isDiscrete"><c>true</c> for step-state metrics like contacts/switches (integer ticks only).</param>
    /// <returns>A configured <see cref="IAxisPreprocessor"/> for the GPU chart renderer.</returns>
    public static IAxisPreprocessor CreateAxisForMetric(string metricKey, string displayName, string unit, bool isDiscrete)
    {
        // Use specialized built-in axes for standard environmental and RF metrics.
        if (string.Equals(metricKey, "temperature", StringComparison.OrdinalIgnoreCase))
            return new TemperaturAxis();
        if (string.Equals(metricKey, "humidity", StringComparison.OrdinalIgnoreCase))
            return new HumidityAxis();
        if (string.Equals(metricKey, "illumination", StringComparison.OrdinalIgnoreCase))
            return new IlluminationAxis();
        if (string.Equals(metricKey, "rssi", StringComparison.OrdinalIgnoreCase))
            return new RssiAxis();

        // Discrete state sensors (0/1/2) use whole-integer formatting with step size 1.
        if (isDiscrete)
            return new NumericAxis(displayName, string.Empty, "0", "0", 1d, CultureInfo.InvariantCulture);

        // Continuous metrics with a known unit (e.g., "ppm", "V") use UnitAxis with a leading space suffix.
        string trimmedUnit = unit?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(trimmedUnit))
        {
            string suffix = $" {trimmedUnit}";
            return new UnitAxis(displayName, suffix, "0.0", "0.00", CultureInfo.InvariantCulture);
        }

        // Unitless continuous numbers fall back to a generic decimal numeric axis.
        return new NumericAxis(displayName, string.Empty, "0.##", "0.####", 2d, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Attempts to convert a single decoded field into an <see cref="EnOceanMetricPoint"/>.
    /// </summary>
    /// <param name="name">Field display name from the EEP decoder.</param>
    /// <param name="valueText">Text representation of the field value.</param>
    /// <param name="unit">Unit text (may be empty).</param>
    /// <param name="numericValue">Optional pre-parsed numeric value supplied by the EEP decoder.</param>
    /// <param name="point">Outputs the created <see cref="EnOceanMetricPoint"/> when the method returns <c>true</c>.</param>
    /// <returns><c>true</c> if the field represents a plottable metric; otherwise <c>false</c>.</returns>
    private static bool TryCreateMetric(
        string name,
        string valueText,
        string unit,
        double? numericValue,
        out EnOceanMetricPoint point)
    {
        // Initialize 'out' parameter before any early returns.
        point = default!;
        // Skip blank names or non-plottable protocol metadata fields.
        if (string.IsNullOrWhiteSpace(name) || IgnoredFieldNames.Contains(name.Trim()))
            return false;

        string cleanName = name.Trim();
        string key = cleanName.ToLowerInvariant();
        string cleanUnit = unit?.Trim() ?? string.Empty;

        // First try mapping known discrete text states (like "Open"/"Closed") to numeric codes (0, 1, 2).
        if (TryMapDiscreteState(cleanName, valueText, out double discreteVal))
        {
            point = new EnOceanMetricPoint(key, cleanName, cleanUnit, discreteVal, IsDiscrete: true);
            return true;
        }

        // Next, if the decoder already provided a finite numeric value (not NaN or Infinity), use it directly.
        if (numericValue.HasValue && double.IsFinite(numericValue.Value))
        {
            // Mark binary/enum sensor fields as discrete even when numericValue was already populated.
            bool isDiscrete = string.Equals(cleanName, "Rocker Action", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cleanName, "Contact", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cleanName, "Magnet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cleanName, "Occupancy", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cleanName, "Key Card", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cleanName, "Switch State", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cleanName, "Window Handle", StringComparison.OrdinalIgnoreCase);

            point = new EnOceanMetricPoint(key, cleanName, cleanUnit, numericValue.Value, isDiscrete);
            return true;
        }

        // Final fallback: try parsing the value text as an invariant-culture floating-point number.
        if (!string.IsNullOrWhiteSpace(valueText) &&
            double.TryParse(valueText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
            double.IsFinite(parsed))
        {
            point = new EnOceanMetricPoint(key, cleanName, cleanUnit, parsed, IsDiscrete: false);
            return true;
        }

        // Non-numeric text fields that aren't recognized discrete states are skipped.
        return false;
    }

    /// <summary>
    /// Maps human-readable discrete EnOcean sensor states (e.g., <c>"Closed"</c>, <c>"Tilted"</c>, <c>"Pressed"</c>)
    /// to integer chart values (<c>0</c>, <c>1</c>, <c>2</c>).
    /// </summary>
    /// <param name="fieldName">Normalized field name.</param>
    /// <param name="valueText">Raw text value from the EEP decoder.</param>
    /// <param name="numeric">Outputs the mapped discrete numeric value when recognized.</param>
    /// <returns><c>true</c> if a discrete state mapping matched; otherwise <c>false</c>.</returns>
    private static bool TryMapDiscreteState(string fieldName, string? valueText, out double numeric)
    {
        numeric = 0;
        if (string.IsNullOrWhiteSpace(valueText))
            return false;

        string val = valueText.Trim();

        // 3-state window handle: Closed (0), Tilted (1), Open (2).
        if (string.Equals(fieldName, "Window Handle", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("Closed", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            if (val.Equals("Tilted", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Open", StringComparison.OrdinalIgnoreCase)) { numeric = 2; return true; }
            return false;
        }

        // BLE/EnOcean magnet sensor: Open (1), Closed (0).
        if (string.Equals(fieldName, "Magnet", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("Open", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Closed", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        // D5-00-01 single-input contact: Closed (1), Open (0).
        if (string.Equals(fieldName, "Contact", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("Closed", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Open", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        // PIR occupancy sensor: Occupied (1), Unoccupied (0).
        if (string.Equals(fieldName, "Occupancy", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("Occupied", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Unoccupied", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        // Hotel/office key card switch: Inserted (1), Removed (0).
        if (string.Equals(fieldName, "Key Card", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("Inserted", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Removed", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        // Actuator/switch state: ON (1), OFF (0).
        if (string.Equals(fieldName, "Switch State", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("ON", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("OFF", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        // F6 rocker switch: any "Pressed ..." action maps to 1, "Released" maps to 0.
        if (string.Equals(fieldName, "Rocker Action", StringComparison.OrdinalIgnoreCase))
        {
            if (val.StartsWith("Pressed", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Released", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        return false;
    }
}

