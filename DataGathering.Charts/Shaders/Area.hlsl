// ============================================================================
// File: Area.hlsl
// Role: Direct3D 11 HLSL GPU shader that draws filled Area charts, StepArea
//       (staircase) charts, and RangeBand (upper/lower confidence ribbon) charts.
// What is an HLSL shader?
//   HLSL (High-Level Shading Language) runs directly on the graphics card (GPU)
//   in two stages:
//   1. Vertex Shader (VSArea / VSStepArea / VSRangeBand): Runs in parallel for
//      each corner of each quad/triangle strip segment, turning raw (X, Y)
//      data points from GPU memory into screen positions.
//   2. Pixel Shader (PSArea): Runs in parallel for every pixel inside those
//      triangles to calculate the final translucent gradient color.
// Connections: Compiled by ShaderLibrary.cs; receives ChartConstantBuffer at
//       register(b0) and SeriesGpuBuffer arrays at t0 (Points) and t1 (LowValues).
// ============================================================================

// Constant Buffer (b0): Read-only block of 112 bytes uploaded from C# (ChartConstantBuffer.cs)
// before every draw call so the GPU knows the current viewport, colors, and flags.
cbuffer ChartCB : register(b0)
{
    // Minimum visible (X, Y) data coordinates at the bottom-left corner of the plot.
    float2 DataMin;
    // Maximum visible (X, Y) data coordinates at the top-right corner of the plot.
    float2 DataMax;
    // Plot rectangle on screen in physical pixels: (Left, Top, Width, Height).
    float4 ChartRectPx;
    // Full Direct3D render-target size in physical pixels: (Width, Height).
    float2 TargetSize;
    // Line stroke width in pixels (unused in Area.hlsl, shared across all shaders).
    float  LineThickness;
    // Marker radius in pixels (unused in Area.hlsl, shared across all shaders).
    float  MarkerSize;
    // Main RGBA series color (each component from 0.0 to 1.0).
    float4 PrimaryColor;
    // Secondary RGBA color (used by Grid.hlsl).
    float4 SecondaryColor;
    // Index of the first visible point in Points (from CPU O(log N) binary-search culling).
    uint   StartIndex;
    // Number of visible points in this draw window.
    uint   PointCount;
    // Bit-packed rendering flags (unused by Area.hlsl, shared layout).
    uint   StyleFlags;
    // Y value of the fill baseline (usually 0.0) down to which Area/StepArea fills extend.
    float  BaselineY;
    // Horizontal bar offset in pixels (used by Bar.hlsl).
    float  BarOffsetPx;
    // Half-width of each bar in pixels (used by Bar.hlsl).
    float  BarHalfWidthPx;
    // Opacity multiplier (0.0 to 1.0) controlling how transparent the filled area looks.
    float  FillOpacity;
    // Reserved padding float keeping the constant buffer aligned to 16-byte GPU registers.
    float  ExtraParam;
};

// Shader Resource View (t0): Read-only GPU array of raw float2(relX, y) points uploaded by SeriesGpuBuffer.
StructuredBuffer<float2> Points    : register(t0);
// Shader Resource View (t1): Parallel GPU array of lower-bound Y floats used only by VSRangeBand.
StructuredBuffer<float>  LowValues : register(t1);

// Data passed from the Vertex Shader to the Pixel Shader (automatically interpolated across triangles).
struct VSAreaOut
{
    // SV_POSITION is a special GPU semantic telling Direct3D the vertex's final clip-space coordinate.
    float4 Pos   : SV_POSITION;
    // Base RGBA color passed down to the pixel shader.
    float4 Color : COLOR0;
    // Vertical gradient factor (0.0 at top curve, 1.0 at baseline) interpolated across each triangle.
    float  Grad  : TEXCOORD0;
};

// Converts a chart data point p = (x, y) into physical screen pixel coordinates inside ChartRectPx.
float2 DataToPixel(float2 p)
{
    // Guard against zero-sized data ranges so division never produces NaN/Infinity.
    float2 range = max(DataMax - DataMin, float2(1e-6, 1e-6));
    // Normalize data position into [0.0 .. 1.0] across the visible viewport.
    float2 norm = (p - DataMin) / range;
    // Map normalized coordinates into ChartRectPx, flipping Y (1.0 - norm.y) because screen pixels grow downward.
    return ChartRectPx.xy + float2(norm.x, 1.0 - norm.y) * ChartRectPx.zw;
}

// Converts screen pixel coordinates (top-left origin, Y downward) into GPU Normalized Device Coordinates (NDC),
// where X runs from -1 (left) to +1 (right) and Y runs from -1 (bottom) to +1 (top).
float2 PixelToNdc(float2 px)
{
    return float2(
        (px.x / TargetSize.x) * 2.0 - 1.0,
        1.0 - (px.y / TargetSize.y) * 2.0);
}

// Vertex Shader for standard smooth-connected Area charts.
// Uses instanced triangle strips: each instance (inst) draws 1 quad (4 vertices: vid 0..3)
// bridging consecutive points Points[idx] and Points[idx + 1] down to BaselineY.
VSAreaOut VSArea(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    VSAreaOut o;
    // Look up the pair of consecutive data points for this segment instance.
    uint idx = StartIndex + inst;
    float2 d0 = Points[idx];
    float2 d1 = Points[idx + 1u];

    // Project both data points and the shared baseline Y into screen pixel coordinates.
    float2 px0 = DataToPixel(d0);
    float2 px1 = DataToPixel(d1);
    float baseY = DataToPixel(float2(d0.x, BaselineY)).y;

    // Emit one of the 4 strip corners: 0 = top-left, 1 = bottom-left, 2 = top-right, 3 = bottom-right.
    // Top corners get Grad = 0.0 (brighter fill); bottom baseline corners get Grad = 1.0 (faded fill).
    float2 px;
    float grad;
    if (vid == 0u)      { px = px0;                  grad = 0.0; }
    else if (vid == 1u) { px = float2(px0.x, baseY); grad = 1.0; }
    else if (vid == 2u) { px = px1;                  grad = 0.0; }
    else                { px = float2(px1.x, baseY); grad = 1.0; }

    // Convert pixel position to GPU NDC (Z=0, W=1 for 2D) and forward color + gradient factor.
    o.Pos = float4(PixelToNdc(px), 0.0, 1.0);
    o.Color = PrimaryColor;
    o.Grad = grad;
    return o;
}

// Vertex Shader for StepArea (staircase) charts.
// Identical to VSArea except the right edge stays flat at d0.y up to d1.x before stepping vertically.
VSAreaOut VSStepArea(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    VSAreaOut o;
    uint idx = StartIndex + inst;
    float2 d0 = Points[idx];
    float2 d1 = Points[idx + 1u];

    // Hold d0.y horizontally until d1.x to create a flat rectangular step.
    float2 px0 = DataToPixel(d0);
    float2 px1 = DataToPixel(float2(d1.x, d0.y));
    float baseY = DataToPixel(float2(d0.x, BaselineY)).y;

    // Emit the 4 corners of the rectangular step column down to BaselineY.
    float2 px;
    float grad;
    if (vid == 0u)      { px = px0;                  grad = 0.0; }
    else if (vid == 1u) { px = float2(px0.x, baseY); grad = 1.0; }
    else if (vid == 2u) { px = px1;                  grad = 0.0; }
    else                { px = float2(px1.x, baseY); grad = 1.0; }

    o.Pos = float4(PixelToNdc(px), 0.0, 1.0);
    o.Color = PrimaryColor;
    o.Grad = grad;
    return o;
}

// Vertex Shader for RangeBand charts (shaded ribbon between upper Points[idx].y and lower LowValues[idx]).
VSAreaOut VSRangeBand(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    VSAreaOut o;
    uint idx = StartIndex + inst;
    // Read upper coordinates from t0 (Points) and matching lower Y bounds from t1 (LowValues).
    float2 d0 = Points[idx];
    float2 d1 = Points[idx + 1u];
    float low0 = LowValues[idx];
    float low1 = LowValues[idx + 1u];

    // Project all 4 corners (top-left, bottom-left, top-right, bottom-right) to screen pixels.
    float2 top0 = DataToPixel(d0);
    float2 bot0 = DataToPixel(float2(d0.x, low0));
    float2 top1 = DataToPixel(d1);
    float2 bot1 = DataToPixel(float2(d1.x, low1));

    // Use gentler Grad values (0.25 to 0.55) so the ribbon keeps a balanced translucent fill top-to-bottom.
    float2 px;
    float grad;
    if (vid == 0u)      { px = top0; grad = 0.25; }
    else if (vid == 1u) { px = bot0; grad = 0.55; }
    else if (vid == 2u) { px = top1; grad = 0.25; }
    else                { px = bot1; grad = 0.55; }

    o.Pos = float4(PixelToNdc(px), 0.0, 1.0);
    o.Color = PrimaryColor;
    o.Grad = grad;
    return o;
}

// Pixel Shader shared by Area, StepArea, and RangeBand.
// Computes a smooth vertical alpha fade from FillOpacity at the top down to 5% of FillOpacity at the baseline.
float4 PSArea(VSAreaOut input) : SV_TARGET
{
    // lerp(a, b, t) linearly blends between full FillOpacity and nearly transparent near the bottom.
    float fade = lerp(FillOpacity, FillOpacity * 0.05, saturate(input.Grad));
    return float4(input.Color.rgb, input.Color.a * fade);
}

