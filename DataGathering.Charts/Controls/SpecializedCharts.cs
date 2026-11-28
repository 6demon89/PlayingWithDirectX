using DataGathering.Charts.Models;
using System.Collections.ObjectModel;
using System.Windows;

namespace DataGathering.Charts.Controls;

public class D3DLineChartHost : D3DChartHost
{
    public D3DLineChartHost()
    {
        ChartType = ChartSeriesType.Line;
    }
}

/// <summary>
/// Drop-in compatible GPU chart host supporting thick anti-aliased lines, shared memory IPC,
/// and all chart types inherited from <see cref="D3DChartHost"/>.
/// </summary>
public class NewD3DChartHost : D3DLineChartHost
{
    public NewD3DChartHost()
    {
        LineThickness = 2f;
    }
}

public class D3DScatterChartHost : D3DChartHost
{
    public D3DScatterChartHost()
    {
        ChartType = ChartSeriesType.Scatter;
        MarkerShape = MarkerShape.Circle;
        MarkerSize = 4f;
    }
}

public class D3DAreaChartHost : D3DChartHost
{
    public D3DAreaChartHost()
    {
        ChartType = ChartSeriesType.Area;
        FillOpacity = 0.36f;
        LineThickness = 2f;
    }
}

public class D3DBarChartHost : D3DChartHost
{
    public D3DBarChartHost()
    {
        ChartType = ChartSeriesType.Bar;
        BarWidthFraction = 0.72f;
        FillOpacity = 0.88f;
    }
}

public class D3DStepChartHost : D3DChartHost
{
    public bool FillArea
    {
        get => (bool)GetValue(FillAreaProperty);
        set => SetValue(FillAreaProperty, value);
    }

    public static readonly DependencyProperty FillAreaProperty =
        DependencyProperty.Register(
            nameof(FillArea),
            typeof(bool),
            typeof(D3DStepChartHost),
            new PropertyMetadata(false, (d, e) =>
            {
                if (d is D3DStepChartHost host)
                    host.ChartType = (bool)e.NewValue ? ChartSeriesType.StepArea : ChartSeriesType.StepLine;
            }));

    public D3DStepChartHost()
    {
        ChartType = ChartSeriesType.StepLine;
    }
}

public class D3DStemChartHost : D3DChartHost
{
    public D3DStemChartHost()
    {
        ChartType = ChartSeriesType.Stem;
        LineThickness = 1.5f;
        MarkerSize = 4f;
    }
}

public class D3DSplineChartHost : D3DChartHost
{
    public D3DSplineChartHost()
    {
        ChartType = ChartSeriesType.Spline;
        LineThickness = 2.2f;
    }
}

public class D3DRangeBandChartHost : D3DChartHost
{
    public D3DRangeBandChartHost()
    {
        ChartType = ChartSeriesType.RangeBand;
        FillOpacity = 0.28f;
        LineThickness = 1.8f;
    }
}

/// <summary>
/// High-speed GPU Histogram control that bins raw numeric samples into evenly spaced frequency columns.
/// </summary>
public class D3DHistogramChartHost : D3DBarChartHost
{
    private readonly ChartSeries _histSeries = new("Histogram", "Frequency");

    public IEnumerable<double>? Values
    {
        get => (IEnumerable<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(
            nameof(Values),
            typeof(IEnumerable<double>),
            typeof(D3DHistogramChartHost),
            new PropertyMetadata(null, OnHistogramChanged));

    public int BinCount
    {
        get => (int)GetValue(BinCountProperty);
        set => SetValue(BinCountProperty, value);
    }

    public static readonly DependencyProperty BinCountProperty =
        DependencyProperty.Register(
            nameof(BinCount),
            typeof(int),
            typeof(D3DHistogramChartHost),
            new PropertyMetadata(40, OnHistogramChanged));

    public D3DHistogramChartHost()
    {
        BarWidthFraction = 0.90f;
        BaselineY = 0f;
        SeriesCollection = new ObservableCollection<ChartSeries> { _histSeries };
    }

    private static void OnHistogramChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DHistogramChartHost host)
            host.RebuildBins();
    }

    public void RebuildBins()
    {
        var values = Values;
        int bins = Math.Clamp(BinCount, 2, 2000);
        if (values is null)
        {
            _histSeries.Clear();
            return;
        }

        double[] raw = values as double[] ?? values.ToArray();
        if (raw.Length == 0)
        {
            _histSeries.Clear();
            return;
        }

        ComputeHistogram(raw, bins, out double[] centers, out float[] counts);
        _histSeries.ReplaceAll(centers, counts);
    }

    public static void ComputeHistogram(ReadOnlySpan<double> samples, int binCount, out double[] binCenters, out float[] binCounts)
    {
        binCount = Math.Clamp(binCount, 1, 10_000);
        binCenters = new double[binCount];
        binCounts = new float[binCount];
        if (samples.IsEmpty)
            return;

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

        if (validCount == 0)
            return;

        if (max <= min)
        {
            binCenters[0] = min;
            binCounts[0] = validCount;
            return;
        }

        double width = (max - min) / binCount;
        double invWidth = 1.0 / width;
        for (int b = 0; b < binCount; b++)
            binCenters[b] = min + (b + 0.5) * width;

        for (int i = 0; i < samples.Length; i++)
        {
            double v = samples[i];
            if (!double.IsFinite(v)) continue;
            int idx = (int)((v - min) * invWidth);
            if (idx >= binCount) idx = binCount - 1;
            else if (idx < 0) idx = 0;
            binCounts[idx]++;
        }
    }
}

