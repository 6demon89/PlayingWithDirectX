// ============================================================================
// File: DataRange.cs
// Purpose: Defines the time-window filter presets available in the BLE charts
//          and data queries so the user can switch between recent hours,
//          today, this week, all history, or a custom date range.
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Represents the selectable time range options for filtering stored BLE sensor readings.
/// C# syntax note: An <c>enum</c> (enumeration) defines a fixed set of named integer constants
/// so code can use readable names like <c>DataRange.Today</c> instead of raw numbers.
/// </summary>
public enum DataRange
{
    /// <summary>Shows readings recorded since the start of the current local day.</summary>
    Today,

    /// <summary>Shows readings recorded during the current week.</summary>
    ThisWeek,

    /// <summary>Shows every stored reading without a time filter.</summary>
    All,

    /// <summary>Shows readings between user-selected start and end timestamps.</summary>
    Custom,

    /// <summary>Shows readings from the rolling last 12 hours.</summary>
    Last12Hours,

    /// <summary>Shows readings from the rolling last 24 hours.</summary>
    Last24Hours
}
