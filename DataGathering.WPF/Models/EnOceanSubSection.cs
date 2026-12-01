// ============================================================================
// File: EnOceanSubSection.cs
// Purpose: Defines the EnOceanSubSection enum, which acts like a set of named
//          tabs (radio buttons) for switching between the five sub-screens inside
//          the EnOcean Live workspace (Live Feed, Charts, Senders, Dongles, Transmit).
// C# keywords used:
//   - "public": makes this type visible to XAML bindings and other classes.
//   - "enum": defines a fixed list of named integer constants so code reads
//     like English (e.g. EnOceanSubSection.Charts) instead of magic numbers.
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Identifies the sub-tabs inside the EnOcean workspace section of the desktop app.
/// </summary>
/// <remarks>
/// Assigning explicit numbers (<c>= 0</c>, <c>= 1</c>, ...) ensures the underlying integer
/// values stay stable across saves or UI bindings even if enum members are reordered later.
/// </remarks>
public enum EnOceanSubSection
{
    /// <summary>Real-time scrolling stream of incoming and outgoing EnOcean radio telegrams.</summary>
    LiveFeed = 0,

    /// <summary>Historical and live time-series charts for EnOcean sensor metrics.</summary>
    Charts = 1,

    /// <summary>Directory and configuration view for known EnOcean sender IDs, aliases, and EEP profiles.</summary>
    Senders = 2,

    /// <summary>Connected USB/FTDI EnOcean ESP3 transceiver dongles and port status.</summary>
    Dongles = 3,

    /// <summary>Panel for composing and transmitting EnOcean ESP3 radio telegrams.</summary>
    Transmit = 4
}
