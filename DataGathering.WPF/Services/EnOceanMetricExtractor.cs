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

    public static IReadOnlyList<EnOceanMetricPoint> Extract(
        IReadOnlyList<EepFieldValue> fields,
        int? rssiDbm)
    {
        var points = new List<EnOceanMetricPoint>(fields.Count + 1);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < fields.Count; i++)
        {
            EepFieldValue field = fields[i];
            if (TryCreateMetric(field.Name, field.Value, field.Unit, field.NumericValue, out var point)
                && seen.Add(point.MetricKey))
            {
                points.Add(point);
            }
        }

        if (rssiDbm.HasValue && seen.Add("rssi"))
            points.Add(new EnOceanMetricPoint("rssi", "RSSI", "dBm", rssiDbm.Value, IsDiscrete: false));

        return points;
    }

    public static IReadOnlyList<EnOceanMetricPoint> Extract(
        IReadOnlyList<EepFieldDto> fields,
        int? rssiDbm)
    {
        var points = new List<EnOceanMetricPoint>(fields.Count + 1);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < fields.Count; i++)
        {
            EepFieldDto field = fields[i];
            if (TryCreateMetric(field.Name, field.Value, field.Unit, field.NumericValue, out var point)
                && seen.Add(point.MetricKey))
            {
                points.Add(point);
            }
        }

        if (rssiDbm.HasValue && seen.Add("rssi"))
            points.Add(new EnOceanMetricPoint("rssi", "RSSI", "dBm", rssiDbm.Value, IsDiscrete: false));

        return points;
    }

    public static int GetSortOrder(string metricKey) =>
        MetricOrder.TryGetValue(metricKey, out int order) ? order : 50;

    public static IAxisPreprocessor CreateAxisForMetric(string metricKey, string displayName, string unit, bool isDiscrete)
    {
        if (string.Equals(metricKey, "temperature", StringComparison.OrdinalIgnoreCase))
            return new TemperaturAxis();
        if (string.Equals(metricKey, "humidity", StringComparison.OrdinalIgnoreCase))
            return new HumidityAxis();
        if (string.Equals(metricKey, "illumination", StringComparison.OrdinalIgnoreCase))
            return new IlluminationAxis();
        if (string.Equals(metricKey, "rssi", StringComparison.OrdinalIgnoreCase))
            return new RssiAxis();

        if (isDiscrete)
            return new NumericAxis(displayName, string.Empty, "0", "0", 1d, CultureInfo.InvariantCulture);

        string trimmedUnit = unit?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(trimmedUnit))
        {
            string suffix = $" {trimmedUnit}";
            return new UnitAxis(displayName, suffix, "0.0", "0.00", CultureInfo.InvariantCulture);
        }

        return new NumericAxis(displayName, string.Empty, "0.##", "0.####", 2d, CultureInfo.InvariantCulture);
    }

    private static bool TryCreateMetric(
        string name,
        string valueText,
        string unit,
        double? numericValue,
        out EnOceanMetricPoint point)
    {
        point = default!;
        if (string.IsNullOrWhiteSpace(name) || IgnoredFieldNames.Contains(name.Trim()))
            return false;

        string cleanName = name.Trim();
        string key = cleanName.ToLowerInvariant();
        string cleanUnit = unit?.Trim() ?? string.Empty;

        if (TryMapDiscreteState(cleanName, valueText, out double discreteVal))
        {
            point = new EnOceanMetricPoint(key, cleanName, cleanUnit, discreteVal, IsDiscrete: true);
            return true;
        }

        if (numericValue.HasValue && double.IsFinite(numericValue.Value))
        {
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

        if (!string.IsNullOrWhiteSpace(valueText) &&
            double.TryParse(valueText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
            double.IsFinite(parsed))
        {
            point = new EnOceanMetricPoint(key, cleanName, cleanUnit, parsed, IsDiscrete: false);
            return true;
        }

        return false;
    }

    private static bool TryMapDiscreteState(string fieldName, string? valueText, out double numeric)
    {
        numeric = 0;
        if (string.IsNullOrWhiteSpace(valueText))
            return false;

        string val = valueText.Trim();

        if (string.Equals(fieldName, "Window Handle", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("Closed", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            if (val.Equals("Tilted", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Open", StringComparison.OrdinalIgnoreCase)) { numeric = 2; return true; }
            return false;
        }

        if (string.Equals(fieldName, "Magnet", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("Open", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Closed", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        if (string.Equals(fieldName, "Contact", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("Closed", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Open", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        if (string.Equals(fieldName, "Occupancy", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("Occupied", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Unoccupied", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        if (string.Equals(fieldName, "Key Card", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("Inserted", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Removed", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        if (string.Equals(fieldName, "Switch State", StringComparison.OrdinalIgnoreCase))
        {
            if (val.Equals("ON", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("OFF", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        if (string.Equals(fieldName, "Rocker Action", StringComparison.OrdinalIgnoreCase))
        {
            if (val.StartsWith("Pressed", StringComparison.OrdinalIgnoreCase)) { numeric = 1; return true; }
            if (val.Equals("Released", StringComparison.OrdinalIgnoreCase)) { numeric = 0; return true; }
            return false;
        }

        return false;
    }
}

