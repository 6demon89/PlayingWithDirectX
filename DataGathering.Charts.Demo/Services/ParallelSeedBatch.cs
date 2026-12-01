// ParallelSeedBatch.cs: Immutable bundle combining every channel's generated batch from one parallel pass,
// along with timing metrics and a compact Y-value sample array for the live histogram chart.
// Think of it like a delivery truck carrying all channel boxes (`ChannelBatch[]`), a stopwatch receipt (`GenerationMs`),
// and a small sample tray (`SampledYForHistogram`) ready for the UI thread to unpack in one shot.
// Fits in DataGathering.Charts.Demo as the event payload raised by `ParallelChartDataSeeder.BatchGenerated` and returned
// by `ParallelChartDataSeeder.GenerateBulkAsync`.
// C# keywords used: `public` (accessible everywhere), `sealed` (cannot be subclassed), `record` (immutable data-holder
// class with auto-generated read-only properties), and arrays (`ChannelBatch[]`, `double[]`).

namespace DataGathering.Charts.Demo.Services;

/// <summary>
/// Immutable container bundling all channels generated in one parallel pass, plus timing statistics
/// and a compact Y-value sample array for updating the live histogram.
/// </summary>
/// <remarks>
/// Using a <c>sealed record</c> lets the background data-generation threads construct a complete snapshot once
/// and hand it safely to the WPF UI thread without locks or accidental mutation.
/// </remarks>
/// <param name="Channels">Generated batches, one <see cref="ChannelBatch"/> per active channel.</param>
/// <param name="TotalNewPoints">Total number of data points produced across all channels in this batch.</param>
/// <param name="GenerationMs">How many milliseconds the parallel CPU generation took.</param>
/// <param name="SampledYForHistogram">Up to 4,000 evenly sampled Y values for updating the histogram chart.</param>
public sealed record ParallelSeedBatch(
    ChannelBatch[] Channels,
    int TotalNewPoints,
    double GenerationMs,
    double[] SampledYForHistogram);
