// ============================================================================
// File: Grid.hlsl
// Role: Direct3D 11 HLSL GPU shader that draws the chart's background grid
//       lines (and axis/border line segments) from a CPU-supplied vertex buffer
//       of screen pixel coordinates (Vertex2 structs).
// Connections: Compiled by ShaderLibrary.cs; reads TargetSize and SecondaryColor
//       from ChartConstantBuffer (register b0) and Vertex2 positions via VSIn.
// ============================================================================

// Constant Buffer (b0): Shared 112-byte parameter block uploaded from C# (ChartConstantBuffer.cs).
// Grid.hlsl primarily uses TargetSize (for pixel-to-NDC conversion) and SecondaryColor (for line color).
cbuffer ChartCB : register(b0)
{
    // Minimum visible (X, Y) data coordinates (unused by Grid.hlsl because grid vertices arrive in pixels).
    float2 DataMin;
    // Maximum visible (X, Y) data coordinates (unused by Grid.hlsl).
    float2 DataMax;
    // Plot rectangle in pixels (unused by Grid.hlsl).
    float4 ChartRectPx;
    // Full render-target dimensions in physical pixels: (Width, Height).
    float2 TargetSize;
    // Line thickness in pixels (unused for hardware 1px line primitives).
    float  LineThickness;
    // Marker size in pixels (unused by Grid.hlsl).
    float  MarkerSize;
    // Primary series color (unused by Grid.hlsl).
    float4 PrimaryColor;
    // RGBA color applied to all grid line vertices rendered by this shader.
    float4 SecondaryColor;
    // First point index (unused by Grid.hlsl).
    uint   StartIndex;
    // Point count (unused by Grid.hlsl).
    uint   PointCount;
    // Style flags (unused by Grid.hlsl).
    uint   StyleFlags;
    // Baseline Y (unused by Grid.hlsl).
    float  BaselineY;
    // Bar offset in pixels (unused by Grid.hlsl).
    float  BarOffsetPx;
    // Bar half-width in pixels (unused by Grid.hlsl).
    float  BarHalfWidthPx;
    // Fill opacity (unused by Grid.hlsl).
    float  FillOpacity;
    // Reserved padding float for 16-byte register alignment.
    float  ExtraParam;
};

// Vertex input layout matching C# Vertex2(float X, float Y) in ChartModels.cs.
struct VSIn
{
    // 2D pixel coordinate supplied by the D3D11 Input Assembler stage.
    float2 Pos : POSITION;
};

// Output sent from VSGrid to PSColor.
struct VSOut
{
    // Final clip-space coordinate in GPU NDC (-1..+1).
    float4 Pos   : SV_POSITION;
    // Line RGBA color passed through to the pixel shader.
    float4 Color : COLOR0;
};

// Vertex Shader: Converts a grid line endpoint from physical pixels into GPU Normalized Device Coordinates (-1..+1).
VSOut VSGrid(VSIn input)
{
    VSOut o;
    // Map pixel X [0..TargetSize.x] -> [-1..+1] and pixel Y [0..TargetSize.y] -> [+1..-1] (Y flipped).
    float2 ndc = float2(
        (input.Pos.x / TargetSize.x) * 2.0 - 1.0,
        1.0 - (input.Pos.y / TargetSize.y) * 2.0);
    o.Pos = float4(ndc, 0.0, 1.0);
    // Tint every grid vertex with SecondaryColor from ChartCB.
    o.Color = SecondaryColor;
    return o;
}

// Pixel Shader: Outputs the interpolated vertex color directly to the render target.
float4 PSColor(VSOut input) : SV_TARGET
{
    return input.Color;
}

