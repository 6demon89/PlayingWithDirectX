// ============================================================================
// File: EnOceanChartLegendItemViewModel.cs
// Role in WPF MVVM Architecture:
//   Defines EnOceanChartLegendItemViewModel, representing one sender's summary
//   row in the EnOcean chart legend (color swatch, alias/ID, latest reading,
//   min..max span, and point count). Think of it like a map legend entry that
//   is freshly built each time the plotted series update.
// C# keywords used:
//   - "public sealed class": non-inheritable class visible to XAML bindings.
//   - "required": compiler-enforced keyword requiring callers to supply this
//     property inside an object initializer (new EnOceanChartLegendItemViewModel { ... }).
//   - "init": makes each property immutable after object construction completes.
// ============================================================================

using System.Windows.Media;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Immutable view-data item representing one sender's row in the EnOcean chart legend.
/// </summary>
/// <remarks>
/// Uses C# <c>required</c> <c>init</c>-only properties so all fields must be supplied when created
/// and cannot be mutated afterward.
/// </remarks>
public sealed class EnOceanChartLegendItemViewModel
{
    /// <summary>
    /// Normalized 32-bit EnOcean Sender ID.
    /// </summary>
    public required string SenderId { get; init; }

    /// <summary>
    /// Friendly alias if assigned, otherwise the Sender ID.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// Secondary Sender ID subtitle (empty when no alias is set to avoid repeating the ID).
    /// </summary>
    public required string SubtitleId { get; init; }

    /// <summary>
    /// WPF color brush matching the sender's line color in the chart.
    /// </summary>
    public required SolidColorBrush SeriesBrush { get; init; }

    /// <summary>
    /// Formatted latest value with unit (e.g. "21.8 °C").
    /// </summary>
    public required string LatestDisplay { get; init; }

    /// <summary>
    /// Formatted minimum-to-maximum span (e.g. "19.5..23.1 °C").
    /// </summary>
    public required string MinMaxDisplay { get; init; }

    /// <summary>
    /// Formatted point count for this sender (e.g. "420 pts").
    /// </summary>
    public required string PointCountDisplay { get; init; }
}
