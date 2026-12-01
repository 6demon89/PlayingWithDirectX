// ChannelBatch.cs: Immutable data packet holding one generated batch of points for a single telemetry channel.
// Think of it like one labeled shipping box containing X timestamps, primary Y readings, and lower-bound Y values
// for a single sensor stream before it is handed to the chart UI.
// Fits in DataGathering.Charts.Demo as the per-channel output produced by ParallelChartDataSeeder and consumed by
// the demo ViewModel to append data into ChartSeries buffers.
// C# keywords used: `public` (visible everywhere), `sealed` (cannot be inherited from), `record` (compact
// immutable data-holder class with auto-generated read-only properties and value equality), and typed arrays (`double[]`, `float[]`).

namespace DataGathering.Charts.Demo.Services;

/// <summary>
/// Immutable data container holding one generated batch of points for a single chart channel.
/// </summary>
/// <remarks>
/// A <c>sealed record</c> is a compact C# reference type designed for storing read-only data that cannot be subclassed;
/// each positional parameter in parentheses automatically becomes a public init-only property.
/// </remarks>
/// <param name="ChannelIndex">Zero-based channel number (0 = first channel, 1 = second, etc.).</param>
/// <param name="Xs">Array of X coordinates (Unix timestamps in seconds).</param>
/// <param name="Ys">Array of primary Y values (for example, simulated temperature in degrees Celsius).</param>
/// <param name="YLows">Array of lower-bound Y values used by range-band charts.</param>
public sealed record ChannelBatch(int ChannelIndex, double[] Xs, float[] Ys, float[] YLows);
