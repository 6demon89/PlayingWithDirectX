// ============================================================================
// File: SensorStatistics.cs
// Purpose: Immutable running-statistics accumulator (count, sum, min, max,
//          average, and latest reading) for a sensor metric such as temperature
//          or RSSI. Supports adding one sample at a time or merging two batches.
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Holds running summary statistics for a numeric sensor measurement stream.
/// C# syntax note: <c>public readonly record struct</c> means this is an immutable value type;
/// calling <see cref="Add"/> or <see cref="Merge"/> returns a brand-new updated value rather
/// than mutating the existing instance in place.
/// </summary>
public readonly record struct SensorStatistics
{
    /// <summary>Gets the total number of readings included in these statistics.</summary>
    public int Count { get; }

    /// <summary>Gets the running sum of all readings (used to compute <see cref="Average"/>).</summary>
    public double Sum { get; }

    /// <summary>Gets the smallest reading observed so far.</summary>
    public float Min { get; }

    /// <summary>Gets the largest reading observed so far.</summary>
    public float Max { get; }

    /// <summary>Gets the most recent reading by timestamp (or the last added reading if timestamps are omitted).</summary>
    public float Latest { get; }

    /// <summary>Gets the timestamp associated with <see cref="Latest"/>.</summary>
    public DateTime LatestAt { get; }

    /// <summary>
    /// Gets a value indicating whether at least one reading has been recorded.
    /// C# syntax note: <c>=&gt; Count &gt; 0</c> is an expression-bodied read-only property.
    /// </summary>
    public bool HasData => Count > 0;

    /// <summary>
    /// Gets the arithmetic mean (<c>Sum / Count</c>), or <c>0</c> when there are no readings yet.
    /// </summary>
    public double Average => Count > 0 ? Sum / Count : 0d;

    /// <summary>
    /// Private constructor used internally by <see cref="Add"/> and <see cref="Merge"/>
    /// to ensure every <see cref="SensorStatistics"/> instance is built in a consistent state.
    /// </summary>
    /// <param name="count">Total sample count.</param>
    /// <param name="sum">Running sum of samples.</param>
    /// <param name="min">Minimum observed value.</param>
    /// <param name="max">Maximum observed value.</param>
    /// <param name="latest">Latest observed value.</param>
    /// <param name="latestAt">Timestamp of the latest value.</param>
    private SensorStatistics(int count, double sum, float min, float max, float latest, DateTime latestAt)
    {
        // Assign all six backing properties of this immutable struct.
        Count = count;
        Sum = sum;
        Min = min;
        Max = max;
        Latest = latest;
        LatestAt = latestAt;
    }

    /// <summary>
    /// Gets an empty <see cref="SensorStatistics"/> with zero count and default field values.
    /// C# syntax note: <c>default</c> produces a zero-initialized struct (<c>Count == 0</c>).
    /// </summary>
    public static SensorStatistics Empty => default;

    /// <summary>
    /// Returns a new <see cref="SensorStatistics"/> that incorporates one additional measurement.
    /// </summary>
    /// <param name="value">The new numeric sensor reading to include.</param>
    /// <param name="timestamp">Optional timestamp of the reading (defaults to <c>DateTime.MinValue</c> if omitted).</param>
    /// <returns>A new <see cref="SensorStatistics"/> updated with <paramref name="value"/>.</returns>
    public SensorStatistics Add(float value, DateTime timestamp = default)
    {
        // First sample initializes min, max, sum, and latest all to this single reading.
        if (Count == 0)
            return new SensorStatistics(1, value, value, value, value, timestamp);

        // Treat the incoming reading as the new "latest" if timestamps aren't provided
        // or if its timestamp is at least as recent as the current LatestAt.
        bool takeNewLatest = timestamp == default || LatestAt == default || timestamp >= LatestAt;

        // Return a new immutable struct with incremented count, updated sum, min/max, and latest.
        return new SensorStatistics(
            Count + 1,
            Sum + value,
            value < Min ? value : Min,
            value > Max ? value : Max,
            takeNewLatest ? value : Latest,
            takeNewLatest ? timestamp : LatestAt);
    }

    /// <summary>
    /// Combines this <see cref="SensorStatistics"/> with another batch's statistics in O(1) time.
    /// </summary>
    /// <param name="other">Another <see cref="SensorStatistics"/> instance to merge with this one.</param>
    /// <returns>A new <see cref="SensorStatistics"/> representing the combined readings.</returns>
    public SensorStatistics Merge(SensorStatistics other)
    {
        // If the other statistics contain no samples, nothing changes; return the current value.
        if (!other.HasData)
            return this;

        // If this instance is empty, simply return the other instance as-is.
        if (!HasData)
            return other;

        // Pick whichever batch has the newer LatestAt timestamp for the merged Latest reading.
        bool takeOtherLatest = other.LatestAt >= LatestAt;

        // Combine counts and sums, take the smaller Min and larger Max, and keep the newer Latest.
        return new SensorStatistics(
            Count + other.Count,
            Sum + other.Sum,
            Min < other.Min ? Min : other.Min,
            Max > other.Max ? Max : other.Max,
            takeOtherLatest ? other.Latest : Latest,
            takeOtherLatest ? other.LatestAt : LatestAt);
    }
}
