// ============================================================================
// File: Bar.hlsl
// Role: Direct3D 11 HLSL GPU shader that renders vertical Bar charts using
//       instanced quads (one rectangular bar per visible data point) with
//       subtle top-to-bottom lighting shading.
// Connections: Compiled by ShaderLibrary.cs; receives ChartConstantBuffer at
//       register(b0) and SeriesGpuBuffer.PointsSrv at register(t0).
// ============================================================================

// Constant Buffer (b0): 112-byte parameter block uploaded from C# (ChartConstantBuffer.cs).
cbuffer ChartCB : register(b0)
{
    // Minimum visible (X, Y) data bounds.
    float2 DataMin;
    // Maximum visible (X, Y) data bounds.
    float2 DataMax;
    // Plot area rectangle in physical pixels: (Left, Top, Width, Height).
    float4 ChartRectPx;
    // Full render-target dimensions in physical pixels: (Width, Height).
    float2 TargetSize;
    // Line thickness in pixels (unused in Bar.hlsl).
    float  LineThickness;
    // Marker radius in pixels (unused in Bar.hlsl).
    float  MarkerSize;
    // Main RGBA color of the bars.
    float4 PrimaryColor;
    // Secondary color (unused in Bar.hlsl).
    float4 SecondaryColor;
    // Index of the first visible point in Points (from CPU O(log N) culling).
    uint   StartIndex;
    // Number of visible points in the current window.
    uint   PointCount;
    // Packed style flags (unused in Bar.hlsl).
    uint   StyleFlags;
    // Data Y baseline (typically 0.0) from which bars grow upward (for positive Y) or downward (for negative Y).
    float  BaselineY;
    // Horizontal pixel shift applied to bars so multiple bar series sit side-by-side without overlapping.
    float  BarOffsetPx;
    // Half of each bar's width in pixels (clamped to at least 0.75 px so bars never vanish).
    float  BarHalfWidthPx;
    // Opacity multiplier (0.0 to 1.0) applied to bar pixels.
    float  FillOpacity;
    // Reserved padding float for 16-byte register alignment.
    float  ExtraParam;
};

// Shader Resource View (t0): GPU array of raw float2(relX, y) data points.
StructuredBuffer<float2> Points : register(t0);

// Vertex-to-Pixel shader payload for each bar quad corner.
struct VSBarOut
{
    // Final clip-space position passed to Direct3D rasterizer.
    float4 Pos   : SV_POSITION;
    // Base RGBA color for the bar.
    float4 Color : COLOR0;
    // Normalized texture coordinates across the bar (U: 0..1 left-to-right, V: 0..1 top-to-bottom).
    float2 Uv    : TEXCOORD0;
};

// Maps a chart data coordinate (x, y) into physical screen pixels inside ChartRectPx.
float2 DataToPixel(float2 p)
{
    float2 range = max(DataMax - DataMin, float2(1e-6, 1e-6));
    float2 norm = (p - DataMin) / range;
    return ChartRectPx.xy + float2(norm.x, 1.0 - norm.y) * ChartRectPx.zw;
}

// Maps physical screen pixels into Direct3D Normalized Device Coordinates (-1..+1).
float2 PixelToNdc(float2 px)
{
    return float2(
        (px.x / TargetSize.x) * 2.0 - 1.0,
        1.0 - (px.y / TargetSize.y) * 2.0);
}

// Vertex Shader: Generates 4 corners (vid = 0..3) for each bar instance (inst = 0..PointCount-1).
VSBarOut VSBar(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    VSBarOut o;
    // Fetch the data point for this bar instance and convert both value and baseline to screen pixels.
    float2 d = Points[StartIndex + inst];
    float2 topPx = DataToPixel(d);
    float baseY = DataToPixel(float2(d.x, BaselineY)).y;

    // Shift center X by BarOffsetPx for multi-series grouping and enforce a minimum half-width of 0.75 px.
    float cx = topPx.x + BarOffsetPx;
    float halfW = max(0.75, BarHalfWidthPx);
    // Order top/bottom pixel Y properly whether the bar goes above or below the baseline.
    float y0 = min(topPx.y, baseY);
    float y1 = max(topPx.y, baseY);
    // Guarantee every bar is at least 1 pixel tall so zero-value bars remain faintly visible.
    if (y1 - y0 < 1.0)
        y0 = y1 - 1.0;

    // Compute corner coordinates from vid: vertices 0,1 are left edge; 2,3 are right edge; even=top, odd=bottom.
    float x = (vid >= 2u) ? (cx + halfW) : (cx - halfW);
    float y = ((vid & 1u) == 0u) ? y0 : y1;
    // Compute normalized [0..1] UVs so the pixel shader knows how close each pixel is to top vs bottom.
    float u = (vid >= 2u) ? 1.0 : 0.0;
    float v = ((vid & 1u) == 0u) ? 0.0 : 1.0;

    o.Pos = float4(PixelToNdc(float2(x, y)), 0.0, 1.0);
    o.Color = PrimaryColor;
    o.Uv = float2(u, v);
    return o;
}

// Pixel Shader: Shades each bar slightly brighter at the top (1.10x) and darker at the bottom (0.78x)
// to give clean visual depth without extra geometry.
float4 PSBar(VSBarOut input) : SV_TARGET
{
    // Interpolate brightness vertically using Uv.y (0 at top -> 1.10, 1 at bottom -> 0.78).
    float shade = lerp(1.10, 0.78, saturate(input.Uv.y));
    // Clamp RGB into [0..1] after brightening so colors never overflow.
    float3 rgb = saturate(input.Color.rgb * shade);
    return float4(rgb, input.Color.a * FillOpacity);
}

