using System.Globalization;

namespace DataGathering.Charts.Axes;

public class TimeAxis : IAxisPreprocessor
{
    public string Label { get; init; } = "Time";
    public bool UseLocalTime { get; init; } = true;

    public string DataToText(double rawData) => DataToText(rawData, 3600d);

    public string DataToText(double rawData, double visibleSpan)
    {
        if (!double.IsFinite(rawData))
            return string.Empty;

        DateTime utc = DateTime.UnixEpoch.AddSeconds(rawData);
        DateTime dt = UseLocalTime ? utc.ToLocalTime() : utc;

        if (visibleSpan >= 86400d)
            return dt.ToString("dd.MM HH:mm");
        if (visibleSpan < 10d)
            return dt.ToString("HH:mm:ss.fff");
        if (visibleSpan < 120d)
            return dt.ToString("HH:mm:ss.f");

        return dt.ToString("HH:mm:ss");
    }
}

public class NumericAxis : IAxisPreprocessor
{
    public string Label { get; }
    public string UnitSuffix { get; }
    public string Format { get; }
    public string HighPrecisionFormat { get; }
    public double HighPrecisionSpanThreshold { get; }
    public IFormatProvider FormatProvider { get; }

    public NumericAxis(
        string label = "Value",
        string unitSuffix = "",
        string format = "0.##",
        string highPrecisionFormat = "0.####",
        double highPrecisionSpanThreshold = 2d,
        IFormatProvider? formatProvider = null)
    {
        Label = label;
        UnitSuffix = unitSuffix;
        Format = format;
        HighPrecisionFormat = highPrecisionFormat;
        HighPrecisionSpanThreshold = highPrecisionSpanThreshold;
        FormatProvider = formatProvider ?? CultureInfo.CurrentCulture;
    }

    public string DataToText(double rawData) =>
        double.IsFinite(rawData)
            ? string.IsNullOrEmpty(UnitSuffix)
                ? rawData.ToString(Format, FormatProvider)
                : $"{rawData.ToString(Format, FormatProvider)}{UnitSuffix}"
            : string.Empty;

    public string DataToText(double rawData, double visibleSpan)
    {
        if (!double.IsFinite(rawData))
            return string.Empty;

        string fmt = visibleSpan < HighPrecisionSpanThreshold ? HighPrecisionFormat : Format;
        return string.IsNullOrEmpty(UnitSuffix)
            ? rawData.ToString(fmt, FormatProvider)
            : $"{rawData.ToString(fmt, FormatProvider)}{UnitSuffix}";
    }
}

public class UnitAxis : NumericAxis
{
    public UnitAxis(
        string label,
        string unitSuffix,
        string format = "0.0",
        string highPrecisionFormat = "0.00",
        IFormatProvider? formatProvider = null)
        : base(label, unitSuffix, format, highPrecisionFormat, 2d, formatProvider)
    {
    }
}

