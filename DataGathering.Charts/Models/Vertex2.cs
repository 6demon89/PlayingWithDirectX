// ============================================================================
// File: Vertex2.cs
// What it is: Minimal 2D floating-point coordinate pair (X, Y) whose memory layout
//             matches a GPU shader's float2 (8 bytes: two consecutive 32-bit floats).
// Analogy: Like a plain 2D pin coordinate ("320.5 pixels across, 140.0 pixels
//          down") ready to hand straight to the graphics card for drawing grid lines.
// Who uses it: Used by D3DChartHost and GPU vertex buffers when building 2D
//              grid and overlay geometry.
// C# keywords:
//   - readonly struct : Immutable value type whose fields sit directly in memory
//                       with no object header, matching GPU vertex buffer strides.
//   - public readonly float : Direct immutable fields readable without property overhead.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Minimal 2D float vertex (<c>X</c>, <c>Y</c>) matching the GPU's <c>float2</c> memory layout for 2D grid/overlay geometry.
/// </summary>
/// <remarks>
/// Occupying exactly 8 contiguous bytes (two <see cref="float"/> fields), arrays of <see cref="Vertex2"/>
/// can be uploaded directly into Direct3D 11 vertex buffers.
/// </remarks>
public readonly struct Vertex2
{
    /// <summary>Screen-space X coordinate in pixels.</summary>
    /// <remarks>Stored as a 32-bit <see cref="float"/> matching HLSL <c>float2.x</c>.</remarks>
    public readonly float X;

    /// <summary>Screen-space Y coordinate in pixels.</summary>
    /// <remarks>Stored as a 32-bit <see cref="float"/> matching HLSL <c>float2.y</c>.</remarks>
    public readonly float Y;

    /// <summary>
    /// Initializes a new 2D vertex at (<paramref name="x"/>, <paramref name="y"/>).
    /// </summary>
    /// <param name="x">Horizontal pixel coordinate.</param>
    /// <param name="y">Vertical pixel coordinate.</param>
    /// <remarks>Constructs an 8-byte GPU-compatible 2D vertex.</remarks>
    public Vertex2(float x, float y)
    {
        // Store the horizontal and vertical screen-space pixel coordinates.
        X = x;
        Y = y;
    }
}
