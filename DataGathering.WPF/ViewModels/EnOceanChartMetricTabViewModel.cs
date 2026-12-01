// ============================================================================
// File: EnOceanChartMetricTabViewModel.cs
// Role in WPF MVVM Architecture:
//   Defines EnOceanChartMetricTabViewModel, representing one dynamically
//   discovered metric pill/tab (e.g. Temperature, Humidity, Rocker State)
//   in the EnOcean Charts workspace. Think of it like a tab button on a
//   dashboard that remembers its metric key, axis formatter, and live counts.
// C# keywords used:
//   - "public sealed partial class": visible to XAML, cannot be inherited, and
//     split across this file plus CommunityToolkit.Mvvm generated code.
//   - "ObservableObject": base class raising PropertyChanged notifications
//     so WPF UI elements update automatically when properties change.
//   - "[ObservableProperty]": attribute on a private "_field" that auto-generates
//     a public property (e.g. "PointCount", "SenderCount", "IsSelected").
// ============================================================================

using CommunityToolkit.Mvvm.ComponentModel;
using DataGathering.Charts;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Represents a single dynamically discovered metric tab (e.g. Temperature, Illumination, Rocker Action)
/// in the EnOcean chart deck.
/// </summary>
/// <remarks>
/// Inherits <see cref="ObservableObject"/> so point/sender counts and selection state update in XAML.
/// </remarks>
public sealed partial class EnOceanChartMetricTabViewModel : ObservableObject
{
    /// <summary>
    /// Internal canonical key identifying the metric across decoders (e.g. "temp_c").
    /// </summary>
    public string MetricKey { get; }

    /// <summary>
    /// Human-readable metric title shown on the tab button (e.g. "Temperature").
    /// </summary>
    public string DisplayName { get; }

    /// <summary>
    /// Measurement unit string (e.g. "°C", "lx", or empty for discrete states).
    /// </summary>
    public string Unit { get; }

    /// <summary>
    /// Y-axis preprocessor configured for this metric's scale and unit formatting.
    /// </summary>
    public IAxisPreprocessor Axis { get; }

    /// <summary>
    /// True for discrete step-state metrics (e.g. switch press, contact open/close) rendered as step lines.
    /// </summary>
    public bool IsDiscrete { get; }

    /// <summary>
    /// Total number of plotted points for this metric across selected senders.
    /// </summary>
    [ObservableProperty] private int _pointCount;

    /// <summary>
    /// Number of distinct selected senders reporting this metric.
    /// </summary>
    [ObservableProperty] private int _senderCount;

    /// <summary>
    /// True when this metric tab is currently active.
    /// </summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>
    /// Short label rendered inside the metric tab pill.
    /// </summary>
    public string BadgeText => DisplayName;

    /// <summary>
    /// Detailed tooltip showing metric name, optional unit, point count, and sender count.
    /// </summary>
    public string TooltipText => string.IsNullOrEmpty(Unit)
        ? $"{DisplayName} · {PointCount:N0} pts across {SenderCount} sender(s)"
        : $"{DisplayName} ({Unit}) · {PointCount:N0} pts across {SenderCount} sender(s)";

    /// <summary>
    /// Initializes a new <see cref="EnOceanChartMetricTabViewModel"/> for a discovered metric.
    /// </summary>
    /// <param name="metricKey">Canonical metric identifier.</param>
    /// <param name="displayName">Human-readable label.</param>
    /// <param name="unit">Unit string (or empty).</param>
    /// <param name="axis">Y-axis preprocessor for this metric.</param>
    /// <param name="isDiscrete">True if values represent discrete states rather than continuous measurements.</param>
    /// <param name="pointCount">Initial total data point count.</param>
    /// <param name="senderCount">Initial distinct sender count.</param>
    public EnOceanChartMetricTabViewModel(
        string metricKey,
        string displayName,
        string unit,
        IAxisPreprocessor axis,
        bool isDiscrete,
        int pointCount,
        int senderCount)
    {
        // Store immutable metadata and initial observable counters.
        MetricKey = metricKey;
        DisplayName = displayName;
        Unit = unit;
        Axis = axis;
        IsDiscrete = isDiscrete;
        _pointCount = pointCount;
        _senderCount = senderCount;
    }
}
