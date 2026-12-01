// ============================================================================
// File: BrushesEnum.cs
// What it is: A numbered lookup list of all 21 UI color/brush slots (Text,
//             Background, Crosshair, TooltipFill, MinimapBg, etc.) cached by
//             the Direct2D/WPF theme renderer.
// Analogy: Like a numbered painter's palette ("slot 0 = text ink, slot 1 =
//          canvas background, slot 5 = crosshair ink") so the renderer can grab
//          any brush instantly by array index instead of searching by name.
// Who uses it: Indexed by RenderResource (Themes\RenderResource.cs) and
//              D3DChartHost during overlay drawing.
// C# keywords:
//   - public enum BrushesEnum : byte : Enumeration backed by an 8-bit unsigned
//     byte (0..255) instead of a 32-bit int for compact memory and array indexing.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Identifies semantic UI brush slots cached by the Direct2D/WPF overlay renderer.
/// Backed by <c>byte</c> (1 byte per value) for compact array indexing.
/// </summary>
/// <remarks>
/// Casting a <see cref="BrushesEnum"/> value to <c>int</c> yields the exact slot index
/// inside the renderer's cached brush array.
/// </remarks>
public enum BrushesEnum : byte
{
    /// <summary>Primary axis and label text color.</summary>
    /// <remarks>Palette slot <c>0</c>.</remarks>
    Text = 0,

    /// <summary>Chart canvas background color.</summary>
    /// <remarks>Palette slot <c>1</c>.</remarks>
    Background = 1,

    /// <summary>Secondary tooltip panel background color.</summary>
    /// <remarks>Palette slot <c>2</c>.</remarks>
    TooltipBackground = 2,

    /// <summary>Interior fill color of highlighted data markers.</summary>
    /// <remarks>Palette slot <c>3</c>.</remarks>
    MarkerFill = 3,

    /// <summary>Primary tooltip card fill color.</summary>
    /// <remarks>Palette slot <c>4</c>.</remarks>
    TooltipFill = 4,

    /// <summary>Crosshair hairline stroke color.</summary>
    /// <remarks>Palette slot <c>5</c>.</remarks>
    Crosshair = 5,

    /// <summary>Background fill of axis cursor readout pills.</summary>
    /// <remarks>Palette slot <c>6</c>.</remarks>
    AxisPillFill = 6,

    /// <summary>Translucent fill inside the box-zoom selection rectangle.</summary>
    /// <remarks>Palette slot <c>7</c>.</remarks>
    SelectionFill = 7,

    /// <summary>Border stroke around the box-zoom selection rectangle.</summary>
    /// <remarks>Palette slot <c>8</c>.</remarks>
    SelectionBorder = 8,

    /// <summary>Border line framing the plot area.</summary>
    /// <remarks>Palette slot <c>9</c>.</remarks>
    PlotBorder = 9,

    /// <summary>Outer halo ring drawn around hovered point markers.</summary>
    /// <remarks>Palette slot <c>10</c>.</remarks>
    MarkerHalo = 10,

    /// <summary>Text color inside tooltip cards.</summary>
    /// <remarks>Palette slot <c>11</c>.</remarks>
    TooltipText = 11,

    /// <summary>Translucent fill inside measurement tool regions.</summary>
    /// <remarks>Palette slot <c>12</c>.</remarks>
    MeasureFill = 12,

    /// <summary>Accent line and text color for the measurement ruler.</summary>
    /// <remarks>Palette slot <c>13</c>.</remarks>
    MeasureAccent = 13,

    /// <summary>Background fill of the overview minimap strip.</summary>
    /// <remarks>Palette slot <c>14</c>.</remarks>
    MinimapBg = 14,

    /// <summary>Highlight fill representing the current viewport window inside the minimap.</summary>
    /// <remarks>Palette slot <c>15</c>.</remarks>
    MinimapWindow = 15,

    /// <summary>Border color of the minimap viewport window.</summary>
    /// <remarks>Palette slot <c>16</c>.</remarks>
    MinimapBorder = 16,

    /// <summary>Background fill of floating HUD status badges.</summary>
    /// <remarks>Palette slot <c>17</c>.</remarks>
    HudBg = 17,

    /// <summary>Background fill of annotation callout badges.</summary>
    /// <remarks>Palette slot <c>18</c>.</remarks>
    AnnotationBg = 18,

    /// <summary>Accent border and pin color for annotations.</summary>
    /// <remarks>Palette slot <c>19</c>.</remarks>
    AnnotationAccent = 19,

    /// <summary>Subdued secondary text color (subtitles, hints, inactive items).</summary>
    /// <remarks>Palette slot <c>20</c>.</remarks>
    MutedText = 20
}
