// ============================================================================
// File: EnOceanSenderConfig.cs
// Purpose: Defines the database entity for user-configured metadata about each
//          EnOcean wireless sensor/sender device.
// Solution Role: Mapped to the "EnOceanSenderConfigs" table in SQLite via
//                DataStorage (EF Core DbContext). Allows the UI and services
//                to remember friendly names (aliases), EnOcean Equipment
//                Profiles (EEP), selection toggles, and notes per Sender ID.
// ============================================================================

namespace DataGathering.DataContext;

/// <summary>
/// Persisted 1-to-1 configuration for an EnOcean sender device (Sender ID mapped to a unique Alias, EEP profile, and visibility).
/// Each instance represents one row in the SQLite &quot;EnOceanSenderConfigs&quot; table.
/// </summary>
public class EnOceanSenderConfig
{
    /// <summary>
    /// Gets or sets the auto-incrementing database primary key that uniquely identifies this configuration row.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the hardware EnOcean Sender ID (typically an 8-character hex identifier such as &quot;0182AB34&quot;).
    /// Initialized to <c>string.Empty</c> (&quot;&quot;) so it is never unexpectedly <c>null</c>; enforced as unique in <c>DataStorage</c>.
    /// </summary>
    public string SenderId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets an optional human-friendly label for the sensor (for example, &quot;Living Room Window&quot;).
    /// The <c>?</c> marks <c>string?</c> as nullable so a sender does not have to have an alias configured yet.
    /// </summary>
    public string? Alias { get; set; }

    /// <summary>
    /// Gets or sets the optional EnOcean Equipment Profile (EEP) code (for example, &quot;D5-00-01&quot;)
    /// that tells the decoder how to interpret the raw radio bytes sent by this device.
    /// </summary>
    public string? EepProfileId { get; set; }

    /// <summary>
    /// Gets or sets whether this sender is currently selected/visible in charts, lists, or live monitoring views.
    /// Defaults to <c>true</c> for newly discovered or created configurations.
    /// </summary>
    public bool IsSelected { get; set; } = true;

    /// <summary>
    /// Gets or sets optional free-form notes about the sensor (such as installation location or battery type).
    /// </summary>
    public string? Notes { get; set; }

    /// <summary>
    /// Gets or sets the UTC (Coordinated Universal Time) timestamp when this configuration entry was first created.
    /// </summary>
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Gets or sets the UTC timestamp when this configuration entry was last modified.
    /// </summary>
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

