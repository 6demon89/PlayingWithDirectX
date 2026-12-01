// UnitAxis.cs: Specialized `NumericAxis` preset for physical engineering measurements that always carry a unit
// (such as " hPa", " °C", or " mA") with fixed 1-decimal normal formatting and 2-decimal zoomed-in formatting.
// Think of it like a pre-calibrated lab meter face where you only supply the quantity name and unit suffix instead of
// configuring all six options on `NumericAxis` every time.
// Fits in DataGathering.Charts.Axes by inheriting `NumericAxis` and is used wherever telemetry charts plot physical units.
// C# keywords used: `public`, `class`, `: NumericAxis` (class inheritance), `: base(...)` (constructor chaining to parent
// class), optional parameters, and nullable reference type (`IFormatProvider?`).

namespace DataGathering.Charts.Axes;

/// <summary>
/// Convenience subclass of <see cref="NumericAxis"/> tailored for physical measurements that always display a unit
/// (defaulting to fixed 1-decimal <c>"0.0"</c> zoomed out and 2-decimal <c>"0.00"</c> zoomed in).
/// </summary>
/// <remarks>
/// Inherits all formatting logic from <see cref="NumericAxis"/> and fixes the high-precision span threshold to <c>2.0</c>.
/// </remarks>
public class UnitAxis : NumericAxis
{
    /// <summary>
    /// Initializes a <see cref="UnitAxis"/> by forwarding settings to the base <see cref="NumericAxis"/> constructor
    /// with a fixed high-precision threshold of <c>2.0</c>.
    /// </summary>
    /// <param name="label">Axis title (for example, "Current").</param>
    /// <param name="unitSuffix">Unit text appended to each value (for example, " A").</param>
    /// <param name="format">Standard numeric format string (defaults to <c>"0.0"</c>).</param>
    /// <param name="highPrecisionFormat">Zoomed-in numeric format string (defaults to <c>"0.00"</c>).</param>
    /// <param name="formatProvider">Optional culture formatter; <c>null</c> uses the system's current culture.</param>
    public UnitAxis(
        string label,
        string unitSuffix,
        string format = "0.0",
        string highPrecisionFormat = "0.00",
        IFormatProvider? formatProvider = null)
        : base(label, unitSuffix, format, highPrecisionFormat, 2d, formatProvider)
    {
        // All initialization is forwarded directly to the base NumericAxis constructor above.
    }
}
