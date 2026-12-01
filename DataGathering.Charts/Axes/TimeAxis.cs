// TimeAxis.cs: Concrete axis formatter that turns raw Unix epoch timestamps (seconds since 1970-01-01)
// into human-readable time or date strings that automatically adapt as you zoom in or out.
// Think of it like a smart wristwatch display: when looking at an entire week it shows day & month,
// at an hour it shows HH:mm:ss, and when zoomed down to a few seconds it reveals milliseconds.
// Fits in DataGathering.Charts.Axes by implementing `IAxisPreprocessor` and is typically assigned to a chart's
// `XAxisPreprocessor` property for time-series sensor plots.
// C# keywords used: `public` (visible everywhere), `class` (reference type), `: IAxisPreprocessor` (implements
// the axis formatting interface), `init` (settable only during object initialization), and `=>` (expression-bodied method).

namespace DataGathering.Charts.Axes;

/// <summary>
/// Formats numeric X values stored as Unix epoch seconds (seconds since 1970-01-01 UTC)
/// into readable timestamps, automatically showing milliseconds when zoomed in closely
/// or date + hours/minutes when zoomed out across days.
/// </summary>
/// <remarks>
/// Implements <see cref="IAxisPreprocessor"/> so chart axis ticks and crosshair hover tooltips stay consistent
/// across any zoom level.
/// </remarks>
public class TimeAxis : IAxisPreprocessor
{
    /// <summary>
    /// Gets or sets the axis title shown to the user (defaults to <c>"Time"</c>).
    /// </summary>
    /// <remarks>
    /// <c>init</c> means this property can be set when creating the object (for example,
    /// <c>new TimeAxis { Label = "UTC" }</c>) and cannot be reassigned afterward.
    /// </remarks>
    public string Label { get; init; } = "Time";

    /// <summary>
    /// Gets or sets whether Unix timestamps are converted to the computer's local time zone (<c>true</c>)
    /// or kept in Coordinated Universal Time / UTC (<c>false</c>).
    /// </summary>
    public bool UseLocalTime { get; init; } = true;

    /// <summary>
    /// Formats a Unix timestamp in seconds using a default 1-hour (3600-second) visible span.
    /// </summary>
    /// <remarks>
    /// The <c>=&gt;</c> arrow defines an expression-bodied method that forwards directly to the two-parameter overload.
    /// </remarks>
    /// <param name="rawData">Seconds elapsed since January 1, 1970 (Unix epoch).</param>
    /// <returns>Formatted time string (<c>HH:mm:ss</c> at the default 3600s span).</returns>
    public string DataToText(double rawData) => DataToText(rawData, 3600d);

    /// <summary>
    /// Formats a Unix timestamp in seconds, choosing a date/time pattern that fits <paramref name="visibleSpan"/>.
    /// </summary>
    /// <param name="rawData">Seconds elapsed since the Unix epoch.</param>
    /// <param name="visibleSpan">Total visible time window on the X axis, in seconds.</param>
    /// <returns>A formatted date/time string, or an empty string if <paramref name="rawData"/> is NaN or Infinity.</returns>
    public string DataToText(double rawData, double visibleSpan)
    {
        // Guard clause: ignore NaN or +/-Infinity so DateTime conversion never throws an overflow exception.
        if (!double.IsFinite(rawData))
            return string.Empty;

        // Convert raw Unix seconds into a UTC DateTime starting from 1970-01-01 00:00:00.
        DateTime utc = DateTime.UnixEpoch.AddSeconds(rawData);
        // Convert to the user's local timezone if UseLocalTime is true; otherwise keep UTC.
        DateTime dt = UseLocalTime ? utc.ToLocalTime() : utc;

        // If 24 hours (86,400 seconds) or more are visible, include day and month (dd.MM HH:mm).
        if (visibleSpan >= 86400d)
            return dt.ToString("dd.MM HH:mm");
        // If zoomed in under 10 seconds, show millisecond precision (HH:mm:ss.fff).
        if (visibleSpan < 10d)
            return dt.ToString("HH:mm:ss.fff");
        // If zoomed in under 2 minutes (120 seconds), show tenths of a second (HH:mm:ss.f).
        if (visibleSpan < 120d)
            return dt.ToString("HH:mm:ss.f");

        // Otherwise show standard hours:minutes:seconds.
        return dt.ToString("HH:mm:ss");
    }
}
