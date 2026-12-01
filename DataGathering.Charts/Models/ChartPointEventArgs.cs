// ============================================================================
// File: ChartPointEventArgs.cs
// What it is: Event payload delivered whenever the user clicks or double-clicks
//             on or near a data point on the chart.
// Analogy: Like a receipt handed to your event handler telling you which data
//          point was clicked, whether it was a double-click, and whether the
//          Ctrl key was held down.
// Who uses it: Raised by D3DChartHost (PointClicked / PointDoubleClicked) and
//              handled by host application code or ViewModels.
// C# keywords:
//   - sealed class : Reference type that cannot be inherited/subclassed.
//   - : EventArgs : Standard .NET base class for event notification payloads.
//   - get-only properties : Read-only properties assigned once in the constructor.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Event arguments passed when the user clicks or double-clicks a data point on the chart.
/// </summary>
/// <remarks>
/// Inherits from <see cref="EventArgs"/> following standard .NET event conventions.
/// </remarks>
public sealed class ChartPointEventArgs : EventArgs
{
    /// <summary>Gets details of the data point that was hit.</summary>
    /// <remarks>Contains the series key, point index, data coordinates, color, and pixel distance.</remarks>
    public ChartPointHit Hit { get; }

    /// <summary>Gets whether the interaction was a double-click.</summary>
    /// <remarks><c>true</c> for a double-click; <c>false</c> for a single click.</remarks>
    public bool IsDoubleClick { get; }

    /// <summary>Gets whether the Ctrl modifier key was held down during the click.</summary>
    /// <remarks>Allows callers to support multi-select or secondary actions on Ctrl+click.</remarks>
    public bool CtrlPressed { get; }

    /// <summary>
    /// Initializes a new <see cref="ChartPointEventArgs"/> instance.
    /// </summary>
    /// <param name="hit">Information about the hit data point.</param>
    /// <param name="isDoubleClick"><c>true</c> if triggered by a double-click.</param>
    /// <param name="ctrlPressed"><c>true</c> if the Ctrl key was pressed.</param>
    /// <remarks>Captures an immutable snapshot of the click context at the moment of the event.</remarks>
    public ChartPointEventArgs(ChartPointHit hit, bool isDoubleClick = false, bool ctrlPressed = false)
    {
        // Store the hit-test result and modifier flags for the event subscriber.
        Hit = hit;
        IsDoubleClick = isDoubleClick;
        CtrlPressed = ctrlPressed;
    }
}
