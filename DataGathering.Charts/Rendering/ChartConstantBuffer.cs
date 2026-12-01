// ============================================================================
// File: ChartConstantBuffer.cs
// Role: Defines the C# memory structure that mirrors the HLSL `cbuffer ChartCB`
//       declared at register(b0) in all 5 GPU shaders. Every draw call uploads
//       this 112-byte block of parameters (viewport bounds, pixel rectangle,
//       colors, stroke/marker sizes, and flags) from CPU to GPU.
// Connections: Uploaded via Direct3D 11 by the chart renderer and read byte-for-byte
//       by Area.hlsl, Bar.hlsl, Grid.hlsl, Lines.hlsl, and Scatter.hlsl.
// ============================================================================

using System.Numerics;
using System.Runtime.InteropServices;

namespace DataGathering.Charts.Rendering;

/// <summary>
/// 112-byte (7 x 16-byte) Direct3D 11 constant buffer shared across all D3D11 chart shaders.
/// Direct3D requires constant buffers to be multiples of 16 bytes, and <c>[StructLayout(LayoutKind.Sequential)]</c>
/// forces C# to keep fields in exact declaration order without rearranging them in memory, matching HLSL <c>cbuffer ChartCB</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ChartConstantBuffer
{
    /// <summary>Slot 0 (bytes 0..7): Minimum visible (X, Y) data coordinates at the bottom-left of the plot.</summary>
    public Vector2 DataMin;
    /// <summary>Slot 0 (bytes 8..15): Maximum visible (X, Y) data coordinates at the top-right of the plot.</summary>
    public Vector2 DataMax;
    /// <summary>Slot 1 (bytes 16..31): Plot rectangle in pixels: (Left, Top, Width, Height).</summary>
    public Vector4 ChartRectPx;
    /// <summary>Slot 2 (bytes 32..47): Full render-target dimensions in physical pixels (Width, Height) for converting pixels to GPU NDC (-1..+1).</summary>
    public Vector2 TargetSize;
    /// <summary>Slot 2 (bytes 40..43): Line stroke thickness in pixels used by thick-line shaders.</summary>
    public float LineThickness;
    /// <summary>Slot 2 (bytes 44..47): Scatter marker radius in pixels used by <c>Scatter.hlsl</c>.</summary>
    public float MarkerSize;
    /// <summary>Slot 3 (bytes 48..63): Main RGBA series color (each channel 0.0 to 1.0).</summary>
    public Vector4 PrimaryColor;
    /// <summary>Slot 4 (bytes 64..79): Secondary RGBA color (used for grid lines in <c>Grid.hlsl</c>).</summary>
    public Vector4 SecondaryColor;
    /// <summary>Slot 5 (bytes 80..83): First visible vertex index in the GPU <c>Points</c> buffer (from O(log N) culling).</summary>
    public uint StartIndex;
    /// <summary>Slot 5 (bytes 84..87): Number of visible points in the current draw window.</summary>
    public uint PointCount;
    /// <summary>Slot 5 (bytes 88..91): Packed bitflags: bits 0..3 = MarkerShape or spline subdivisions, bits 8..11 = LineStyle.</summary>
    public uint StyleFlags;
    /// <summary>Slot 5 (bytes 92..95): Y data coordinate of the baseline (typically 0) for Area, Bar, and Stem charts.</summary>
    public float BaselineY;
    /// <summary>Slot 6 (bytes 96..99): Horizontal pixel offset applied to grouped bars so multiple bar series sit side by side.</summary>
    public float BarOffsetPx;
    /// <summary>Slot 6 (bytes 100..103): Half-width of each bar in pixels.</summary>
    public float BarHalfWidthPx;
    /// <summary>Slot 6 (bytes 104..107): Opacity multiplier (0.0 to 1.0) for Area, RangeBand, and Bar fills.</summary>
    public float FillOpacity;
    /// <summary>Slot 6 (bytes 108..111): Reserved 4-byte padding/extension float completing the seventh 16-byte GPU register.</summary>
    public float ExtraParam;

    /// <summary>Exact byte size (112 = 7 * 16 bytes) passed when creating the Direct3D 11 constant buffer.</summary>
    public const int SizeInBytes = 112;
}

