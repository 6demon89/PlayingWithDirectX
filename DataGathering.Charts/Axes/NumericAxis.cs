// NumericAxis.cs: General-purpose numeric axis formatter with optional unit suffixes and zoom-aware decimal precision.
// Think of it like a digital caliper or ruler that displays coarse decimals when measuring across a wide range,
// then automatically reveals extra decimal digits as soon as you zoom into a tiny interval.
// Fits in DataGathering.Charts.Axes as the standard numeric `IAxisPreprocessor` implementation and serves as the
// base class for `UnitAxis`.
// C# keywords used: `public`, `class`, `: IAxisPreprocessor` (interface implementation), read-only auto-properties
// (`{ get; }`), optional parameters (`= "Value"`), nullable reference type (`IFormatProvider?`), and null-coalescing (`??`).

using System.Globalization;

namespace DataGathering.Charts.Axes;

/// <summary>
/// Formats general numeric axis values with optional unit suffixes (such as " V", " °C", or "%")
/// and automatically switches to a higher-precision format string when the user zooms in tightly.
/// </summary>
/// <remarks>
/// Implements <see cref="IAxisPreprocessor"/> and can be used directly or subclassed (for example by <see cref="UnitAxis"/>).
/// </remarks>
public class NumericAxis : IAxisPreprocessor
{
    /// <summary>Gets the axis title (for example, "Voltage").</summary>
    public string Label { get; }

    /// <summary>Gets the optional unit text appended after each formatted number (for example, " mV").</summary>
    public string UnitSuffix { get; }

    /// <summary>Gets the standard .NET numeric format string used when zoomed out (default <c>"0.##"</c>).</summary>
    public string Format { get; }

    /// <summary>Gets the finer numeric format string used when zoomed in below <see cref="HighPrecisionSpanThreshold"/>.</summary>
    public string HighPrecisionFormat { get; }

    /// <summary>Gets the visible axis span below which <see cref="HighPrecisionFormat"/> is used instead of <see cref="Format"/>.</summary>
    public double HighPrecisionSpanThreshold { get; }

    /// <summary>Gets the culture/locale rules (decimal separator, etc.) used when formatting numbers.</summary>
    public IFormatProvider FormatProvider { get; }

    /// <summary>
    /// Creates a new <see cref="NumericAxis"/> formatter with configurable label, unit suffix, and precision formats.
    /// </summary>
    /// <param name="label">Axis title displayed along the chart axis.</param>
    /// <param name="unitSuffix">Optional unit suffix appended after formatted values.</param>
    /// <param name="format">Default .NET numeric format string when the visible span is wide.</param>
    /// <param name="highPrecisionFormat">Higher-precision format string when zoomed in closely.</param>
    /// <param name="highPrecisionSpanThreshold">Visible span threshold below which <paramref name="highPrecisionFormat"/> activates.</param>
    /// <param name="formatProvider">Optional culture formatter; <c>null</c> defaults to <see cref="CultureInfo.CurrentCulture"/>.</param>
    public NumericAxis(
        string label = "Value",
        string unitSuffix = "",
        string format = "0.##",
        string highPrecisionFormat = "0.####",
        double highPrecisionSpanThreshold = 2d,
        IFormatProvider? formatProvider = null)
    {
        // Store configuration values on read-only properties.
        Label = label;
        UnitSuffix = unitSuffix;
        Format = format;
        HighPrecisionFormat = highPrecisionFormat;
        HighPrecisionSpanThreshold = highPrecisionSpanThreshold;
        // The null-coalescing operator (??) falls back to CurrentCulture when formatProvider is null.
        FormatProvider = formatProvider ?? CultureInfo.CurrentCulture;
    }

    /// <summary>
    /// Formats <paramref name="rawData"/> using the standard <see cref="Format"/> and optional <see cref="UnitSuffix"/>.
    /// </summary>
    /// <param name="rawData">The numeric coordinate to format.</param>
    /// <returns>The formatted string, or empty string if <paramref name="rawData"/> is not finite.</returns>
    public string DataToText(double rawData) =>
        double.IsFinite(rawData)
            ? string.IsNullOrEmpty(UnitSuffix)
                ? rawData.ToString(Format, FormatProvider)
                : $"{rawData.ToString(Format, FormatProvider)}{UnitSuffix}"
            : string.Empty;

    /// <summary>
    /// Formats <paramref name="rawData"/>, choosing <see cref="HighPrecisionFormat"/> when <paramref name="visibleSpan"/>
    /// is smaller than <see cref="HighPrecisionSpanThreshold"/>.
    /// </summary>
    /// <param name="rawData">The numeric coordinate to format.</param>
    /// <param name="visibleSpan">The currently visible range on this axis.</param>
    /// <returns>The formatted string with optional unit suffix, or empty string if not finite.</returns>
    public string DataToText(double rawData, double visibleSpan)
    {
        // Guard clause: return empty text for NaN or +/-Infinity.
        if (!double.IsFinite(rawData))
            return string.Empty;

        // Pick the higher-precision format string when the user has zoomed into a small range.
        string fmt = visibleSpan < HighPrecisionSpanThreshold ? HighPrecisionFormat : Format;
        // Return the formatted number alone if there is no unit suffix, or concatenate the suffix via string interpolation ($"...").
        return string.IsNullOrEmpty(UnitSuffix)
            ? rawData.ToString(fmt, FormatProvider)
            : $"{rawData.ToString(fmt, FormatProvider)}{UnitSuffix}";
    }
}
