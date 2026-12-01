// ============================================================================
// File: EnOceanChartRange.cs
// Purpose: Defines the EnOceanChartRange enum, representing the selectable
//          time-window presets (like "Last 12 Hours", "Today", or "Custom")
//          for querying and displaying EnOcean sensor charts.
// C# keywords used:
//   - "public": allows ViewModels, services, and XAML views to use this type.
//   - "enum": creates a strongly typed list of named constants backed by ints.
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Represents the selectable time-window presets for EnOcean charts.
/// </summary>
/// <remarks>
/// Think of this as the preset dial on a chart toolbar: each named value tells the
/// workbench how far back in SQLite history to look (or whether to show only live data).
/// </remarks>
public enum EnOceanChartRange
{
    /// <summary>Rolling 12-hour window ending at the current time.</summary>
    Last12Hours = 0,

    /// <summary>Rolling 24-hour window ending at the current time.</summary>
    Last24Hours = 1,

    /// <summary>Since midnight local time today.</summary>
    Today = 2,

    /// <summary>Since the start of the current week.</summary>
    ThisWeek = 3,

    /// <summary>All stored historical EnOcean data.</summary>
    All = 4,

    /// <summary>Only live packets received during the current session (no historical DB load).</summary>
    LiveOnly = 5,

    /// <summary>User-specified custom start and end timestamps.</summary>
    Custom = 6
}
