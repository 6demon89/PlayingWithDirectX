// NewD3DChartHost.cs: Drop-in compatible GPU line chart host defaulting to a crisp 2-pixel anti-aliased stroke.
// Think of it like a "Plus" edition of `D3DLineChartHost` that automatically draws slightly thicker, easier-to-read
// lines out of the box while keeping full compatibility with legacy XAML bindings and shared-memory IPC.
// Fits in DataGathering.Charts.Controls by inheriting `D3DLineChartHost` (which itself inherits `D3DChartHost`).
// C# keywords used: `public`, `class`, `: D3DLineChartHost` (subclass inheritance), and `2f` (32-bit `float` literal).

namespace DataGathering.Charts.Controls;

/// <summary>
/// Drop-in compatible GPU chart host supporting thick anti-aliased lines, shared memory IPC,
/// and all chart types inherited from <see cref="D3DChartHost"/>.
/// </summary>
/// <remarks>
/// Inherits <see cref="D3DLineChartHost"/> and increases the default <see cref="D3DChartHost.LineThickness"/>
/// to 2 pixels for clearer visual contrast on high-DPI displays.
/// </remarks>
public class NewD3DChartHost : D3DLineChartHost
{
    /// <summary>
    /// Initializes a new <see cref="NewD3DChartHost"/> defaulting to a 2-pixel stroke width.
    /// </summary>
    public NewD3DChartHost()
    {
        // Increase default line width from 1 px to 2 px for crisp anti-aliased visibility.
        LineThickness = 2f;
    }
}
