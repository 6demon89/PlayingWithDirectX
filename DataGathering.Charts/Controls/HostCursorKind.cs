// HostCursorKind.cs: Enumeration of standard Windows mouse pointer shapes supported by `D3DHost` child windows.
// Think of it like a small icon menu for the mouse cursor (arrow, crosshair, pointing hand, or drag/resize arrows)
// so chart controls can change the pointer to match what the user is hovering over or dragging.
// Fits in DataGathering.Charts.Controls as the cursor-shape parameter passed to `D3DHost.SetHostCursor` when
// hovering over plots, panning, zooming, or dragging axes.
// C# keywords used: `public` (visible everywhere) and `enum` (a fixed set of named integer constants).

namespace DataGathering.Charts.Controls;

/// <summary>
/// Represents the standard mouse cursor shapes that <see cref="D3DHost"/> can display over its native Win32 window.
/// </summary>
/// <remarks>
/// In C#, an <c>enum</c> (enumeration) defines a fixed set of named integer constants so code reads clearly
/// instead of passing raw Win32 cursor resource numbers directly.
/// </remarks>
public enum HostCursorKind
{
    /// <summary>Standard pointer arrow cursor.</summary>
    Arrow = 0,

    /// <summary>Crosshair cursor used for precision picking or zooming.</summary>
    Cross = 1,

    /// <summary>Pointing hand cursor used to indicate clickable or hoverable items.</summary>
    Hand = 2,

    /// <summary>Four-way move arrow cursor used when panning in any direction.</summary>
    SizeAll = 3,

    /// <summary>Horizontal double-arrow cursor (West-East) used for horizontal resizing or X-axis dragging.</summary>
    SizeWE = 4,

    /// <summary>Vertical double-arrow cursor (North-South) used for vertical resizing or Y-axis dragging.</summary>
    SizeNS = 5
}
