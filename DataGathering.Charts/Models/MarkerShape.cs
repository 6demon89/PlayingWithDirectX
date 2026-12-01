// ============================================================================
// File: MarkerShape.cs
// What it is: Lists the 6 geometric shapes (Circle, Square, Diamond, Triangle,
//             Cross, Ring) drawn at individual data points by the GPU scatter shader.
// Analogy: Like picking the stamp shape you press onto each data point on a map
//          so different sensor series stay easy to tell apart even in black-and-white.
// Who uses it: Set on ChartSeries.MarkerShape and packed into the lower 4 bits
//              of ChartConstantBuffer.StyleFlags for Scatter.hlsl.
// C# keywords:
//   - public enum : Named set of integer constants (0..5) packed into GPU shader flags.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Selects the marker shape rendered by <c>Scatter.hlsl</c> via signed-distance-field (SDF) math.
/// The integer value (0..5) is packed into the lower 4 bits of <c>ChartConstantBuffer.StyleFlags</c>.
/// </summary>
/// <remarks>
/// Signed-distance-field rendering keeps marker edges razor-sharp at any DPI scaling or zoom level.
/// </remarks>
public enum MarkerShape
{
    /// <summary>Filled circular dot (shader shape 0).</summary>
    /// <remarks>Shader SDF ID <c>0</c>.</remarks>
    Circle = 0,

    /// <summary>Filled square (shader shape 1).</summary>
    /// <remarks>Shader SDF ID <c>1</c>.</remarks>
    Square = 1,

    /// <summary>Filled 45-degree diamond (shader shape 2).</summary>
    /// <remarks>Shader SDF ID <c>2</c>.</remarks>
    Diamond = 2,

    /// <summary>Filled upward-pointing equilateral triangle (shader shape 3).</summary>
    /// <remarks>Shader SDF ID <c>3</c>.</remarks>
    Triangle = 3,

    /// <summary>Filled plus-sign cross (shader shape 4).</summary>
    /// <remarks>Shader SDF ID <c>4</c>.</remarks>
    Cross = 4,

    /// <summary>Hollow circular ring (shader shape 5).</summary>
    /// <remarks>Shader SDF ID <c>5</c>.</remarks>
    Ring = 5
}
