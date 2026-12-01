// ============================================================================
// File: Scatter.hlsl
// Role: Direct3D 11 HLSL GPU shader that renders crisp, anti-aliased point
//       markers (Circle, Square, Diamond, Triangle, Cross, Ring) for Scatter
//       charts and for ShowMarkers overlays on Line/Spline/Stem series.
//       Instead of drawing complex polygon meshes per dot, each marker is a
//       single 4-vertex quad whose shape is carved cleanly in the Pixel Shader
//       using Signed Distance Field (SDF) math.
// Connections: Compiled by ShaderLibrary.cs; receives ChartConstantBuffer at
//       register(b0) and SeriesGpuBuffer.PointsSrv at register(t0).
// ============================================================================

// Constant Buffer (b0): Shared 112-byte parameter block uploaded from C# (ChartConstantBuffer.cs).
cbuffer ChartCB : register(b0)
{
    // Minimum visible (X, Y) data coordinates.
    float2 DataMin;
    // Maximum visible (X, Y) data coordinates.
    float2 DataMax;
    // Plot rectangle in physical pixels: (Left, Top, Width, Height).
    float4 ChartRectPx;
    // Full render-target dimensions in physical pixels: (Width, Height).
    float2 TargetSize;
    // Line thickness in pixels (unused in Scatter.hlsl).
    float  LineThickness;
    // Marker radius in pixels (clamped to at least 1.0 px in VSScatter).
    float  MarkerSize;
    // Main RGBA color for the markers.
    float4 PrimaryColor;
    // Secondary color (unused in Scatter.hlsl).
    float4 SecondaryColor;
    // First visible point index in Points (from CPU O(log N) culling).
    uint   StartIndex;
    // Number of visible points in the current window.
    uint   PointCount;
    // Packed flags: lower 4 bits (0..3) select MarkerShape (0=Circle .. 5=Ring).
    uint   StyleFlags;
    // Baseline Y (unused in Scatter.hlsl).
    float  BaselineY;
    // Bar offset (unused in Scatter.hlsl).
    float  BarOffsetPx;
    // Bar half-width (unused in Scatter.hlsl).
    float  BarHalfWidthPx;
    // Fill opacity (unused in Scatter.hlsl).
    float  FillOpacity;
    // Reserved padding float for 16-byte GPU alignment.
    float  ExtraParam;
};

// Shader Resource View (t0): Raw float2(relX, y) data points stored on the GPU.
StructuredBuffer<float2> Points : register(t0);

// Vertex-to-Pixel shader payload for each marker billboard quad.
struct VSScatterOut
{
    // Final clip-space coordinate in GPU NDC (-1..+1).
    float4 Pos     : SV_POSITION;
    // Marker RGBA color.
    float4 Color   : COLOR0;
    // Pixel offset relative to the marker's center (0, 0), used by SDF shape math in PSScatter.
    float2 LocalPx : TEXCOORD0;
    // Target marker radius in pixels.
    float  Radius  : TEXCOORD1;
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

// Vertex Shader: Emits a small square quad around each visible data point (1 instance per point).
VSScatterOut VSScatter(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    VSScatterOut o;
    // Project the data point to its center pixel on screen.
    float2 centerPx = DataToPixel(Points[StartIndex + inst]);
    // Enforce at least 1.0 px radius and pad quad by 1.25 px for smooth anti-aliasing outside the shape boundary.
    float r = max(1.0, MarkerSize);
    float extent = r + 1.25;

    // Select one of the 4 quad corners: (-1,-1), (-1,+1), (+1,-1), (+1,+1).
    float2 corner = float2(
        (vid >= 2u) ? 1.0 : -1.0,
        ((vid & 1u) == 0u) ? -1.0 : 1.0);

    float2 local = corner * extent;
    o.Pos = float4(PixelToNdc(centerPx + local), 0.0, 1.0);
    o.Color = PrimaryColor;
    o.LocalPx = local;
    o.Radius = r;
    return o;
}

// Signed Distance Field (SDF) for an upward-pointing equilateral triangle of radius r centered at (0, 0).
// Returns negative values inside the triangle, 0 on the border, and positive values outside.
float SdEquilateralTriangle(float2 p, float r)
{
    // sqrt(3) constant used for 60-degree equilateral triangle symmetry folding.
    const float k = 1.7320508;
    p.x = abs(p.x) - r;
    p.y = -p.y + r / k;
    if (p.x + k * p.y > 0.0)
        p = float2(p.x - k * p.y, -k * p.x - p.y) * 0.5;
    p.x -= clamp(p.x, -2.0 * r, 0.0);
    return -length(p) * sign(p.y);
}

// Pixel Shader: Evaluates the selected shape's Signed Distance Field (d) at pixel offset LocalPx
// and applies smooth anti-aliasing around d = 0.
float4 PSScatter(VSScatterOut input) : SV_TARGET
{
    float2 p = input.LocalPx;
    float r = input.Radius;
    // Read MarkerShape enum value (0..5) from the lowest 4 bits of StyleFlags.
    uint shape = StyleFlags & 0xFu;
    float d;

    if (shape == 0u) // Circle
    {
        // Distance from center minus radius.
        d = length(p) - r;
    }
    else if (shape == 1u) // Square
    {
        // Axis-aligned box SDF scaled slightly (0.85x) so its visual area matches a circle of radius r.
        float2 q = abs(p) - r * 0.85;
        d = max(q.x, q.y);
    }
    else if (shape == 2u) // Diamond
    {
        // Manhattan distance (|x| + |y|) rotated 45 degrees gives a diamond.
        d = (abs(p.x) + abs(p.y)) * 0.70710678 - r * 0.85;
    }
    else if (shape == 3u) // Triangle
    {
        d = SdEquilateralTriangle(p, r * 0.95);
    }
    else if (shape == 4u) // Cross
    {
        // Union (min) of a vertical bar and a horizontal bar forming a '+' sign.
        float arm = max(1.0, r * 0.30);
        float d1 = max(abs(p.x) - arm, abs(p.y) - r);
        float d2 = max(abs(p.y) - arm, abs(p.x) - r);
        d = min(d1, d2);
    }
    else // Ring (5)
    {
        // Hollow circle obtained by taking the absolute distance to a mid-ring radius minus half the stroke width.
        float stroke = max(1.0, r * 0.28);
        d = abs(length(p) - (r - stroke * 0.5)) - stroke * 0.5;
    }

    // Smooth anti-aliased edge transition across [-0.65 .. +0.75] pixels around the boundary d = 0.
    float aa = 1.0 - smoothstep(-0.65, 0.75, d);
    float alpha = input.Color.a * aa;
    // Discard completely transparent pixels outside the marker so they don't overwrite anything.
    clip(alpha - 0.004);
    return float4(input.Color.rgb, alpha);
}

