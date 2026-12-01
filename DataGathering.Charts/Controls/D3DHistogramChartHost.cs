// D3DHistogramChartHost.cs: High-speed GPU histogram WPF control that bins raw numeric samples into equal-width
// frequency columns using zero-allocation `ReadOnlySpan<double>` math.
// Think of it like sorting a bucket of numbered marbles into evenly spaced slots (bins) and drawing a bar chart
// showing how many marbles landed in each slot.
// Fits in DataGathering.Charts.Controls by inheriting `D3DBarChartHost` and exposing `Values`, `BinCount`,
// `RebuildBins`, and the static `ComputeHistogram` helper (also called directly by unit tests).
// C# keywords used: `public`, `class`, `: D3DBarChartHost` (inheritance), `private readonly`, `static readonly`
// (`DependencyProperty`), `nullable` (`?`), `ReadOnlySpan<double>` (stack-only slice view), and `out` parameters.

using DataGathering.Charts.Models;
using System.Collections.ObjectModel;
using System.Windows;

namespace DataGathering.Charts.Controls;

/// <summary>
/// High-speed GPU Histogram control that bins raw numeric samples into evenly spaced frequency columns.
/// </summary>
/// <remarks>
/// Inherits bar-chart GPU rendering from <see cref="D3DBarChartHost"/> and automatically recomputes bins whenever
/// <see cref="Values"/> or <see cref="BinCount"/> changes via WPF <see cref="DependencyProperty"/> callbacks.
/// </remarks>
public class D3DHistogramChartHost : D3DBarChartHost
{
    /// <summary>
    /// Internal single-series buffer holding computed bin centers (X) and sample counts (Y).
    /// </summary>
    /// <remarks>
    /// <c>readonly</c> ensures the series object reference stays fixed for the lifetime of this control.
    /// </remarks>
    private readonly ChartSeries _histSeries = new("Histogram", "Frequency");

    /// <summary>
    /// Gets or sets the raw numeric sample sequence to bin into the histogram.
    /// Changing this property automatically triggers <see cref="RebuildBins"/>.
    /// </summary>
    public IEnumerable<double>? Values
    {
        get => (IEnumerable<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    /// <summary>Identifies the <see cref="Values"/> WPF <see cref="DependencyProperty"/>.</summary>
    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(
            nameof(Values),
            typeof(IEnumerable<double>),
            typeof(D3DHistogramChartHost),
            new PropertyMetadata(null, OnHistogramChanged));

    /// <summary>
    /// Gets or sets the desired number of equal-width histogram bins (clamped between 2 and 2,000 during rebuild).
    /// </summary>
    public int BinCount
    {
        get => (int)GetValue(BinCountProperty);
        set => SetValue(BinCountProperty, value);
    }

    /// <summary>Identifies the <see cref="BinCount"/> WPF <see cref="DependencyProperty"/>.</summary>
    public static readonly DependencyProperty BinCountProperty =
        DependencyProperty.Register(
            nameof(BinCount),
            typeof(int),
            typeof(D3DHistogramChartHost),
            new PropertyMetadata(40, OnHistogramChanged));

    /// <summary>
    /// Initializes a new <see cref="D3DHistogramChartHost"/> with wide bars (90% slot width), zero baseline, and its internal frequency series.
    /// </summary>
    public D3DHistogramChartHost()
    {
        // Make adjacent histogram bars nearly touch (90% width) and anchor bar bottoms at y = 0.
        BarWidthFraction = 0.90f;
        BaselineY = 0f;
        // Bind the inherited SeriesCollection to our single internal `_histSeries`.
        SeriesCollection = new ObservableCollection<ChartSeries> { _histSeries };
    }

    /// <summary>
    /// WPF property-changed callback invoked whenever <see cref="Values"/> or <see cref="BinCount"/> changes.
    /// </summary>
    /// <param name="d">The dependency object whose property changed (expected to be a <see cref="D3DHistogramChartHost"/>).</param>
    /// <param name="e">Event arguments describing the property change.</param>
    private static void OnHistogramChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DHistogramChartHost host)
            host.RebuildBins();
    }

    /// <summary>
    /// Recomputes histogram bin centers and frequencies from <see cref="Values"/> and updates the rendered bar series.
    /// </summary>
    public void RebuildBins()
    {
        var values = Values;
        // Keep bin count within practical interactive visual limits (2..2000).
        int bins = Math.Clamp(BinCount, 2, 2000);
        // Guard clause: clear bars if Values is null.
        if (values is null)
        {
            _histSeries.Clear();
            return;
        }

        // Reuse the array directly if `values` is already a `double[]` (`as` + null-coalescing `??`), otherwise materialize with `ToArray()`.
        double[] raw = values as double[] ?? values.ToArray();
        if (raw.Length == 0)
        {
            _histSeries.Clear();
            return;
        }

        // Compute bin midpoints and counts, then atomically replace the series data for GPU upload.
        ComputeHistogram(raw, bins, out double[] centers, out float[] counts);
        _histSeries.ReplaceAll(centers, counts);
    }

    /// <summary>
    /// Bins raw numeric <paramref name="samples"/> into <paramref name="binCount"/> equal-width intervals across the finite min..max range.
    /// </summary>
    /// <param name="samples">Contiguous read-only span of input sample values (non-finite values like <c>NaN</c> or <c>Infinity</c> are ignored).</param>
    /// <param name="binCount">Requested number of bins (clamped to <c>1..10,000</c>).</param>
    /// <param name="binCenters">Output array receiving the X midpoint of each bin.</param>
    /// <param name="binCounts">Output array receiving the sample frequency count in each bin.</param>
    public static void ComputeHistogram(ReadOnlySpan<double> samples, int binCount, out double[] binCenters, out float[] binCounts)
    {
        // Clamp binCount and pre-allocate output arrays so callers always receive non-null arrays.
        binCount = Math.Clamp(binCount, 1, 10_000);
        binCenters = new double[binCount];
        binCounts = new float[binCount];
        // Guard clause: empty input span leaves zeroed arrays.
        if (samples.IsEmpty)
            return;

        // First pass: find the minimum and maximum among finite numbers (skipping NaN / +/-Infinity).
        double min = double.MaxValue;
        double max = double.MinValue;
        int validCount = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            double v = samples[i];
            if (!double.IsFinite(v)) continue;
            validCount++;
            if (v < min) min = v;
            if (v > max) max = v;
        }

        // If every sample was NaN or Infinity, exit with empty counts.
        if (validCount == 0)
            return;

        // Degenerate case: all valid samples have the exact same value, so place all counts in bin 0.
        if (max <= min)
        {
            binCenters[0] = min;
            binCounts[0] = validCount;
            return;
        }

        // Compute equal bin width and its reciprocal (`invWidth`) so the counting loop multiplies instead of dividing.
        double width = (max - min) / binCount;
        double invWidth = 1.0 / width;
        // Precompute the center X coordinate of every bin: min + (b + 0.5) * width.
        for (int b = 0; b < binCount; b++)
            binCenters[b] = min + (b + 0.5) * width;

        // Second pass: map each finite sample into its bin index [0 .. binCount - 1] and increment its count.
        for (int i = 0; i < samples.Length; i++)
        {
            double v = samples[i];
            if (!double.IsFinite(v)) continue;
            int idx = (int)((v - min) * invWidth);
            // Clamp the maximum endpoint (`v == max` yields `idx == binCount`) back into the last bin.
            if (idx >= binCount) idx = binCount - 1;
            else if (idx < 0) idx = 0;
            binCounts[idx]++;
        }
    }
}
