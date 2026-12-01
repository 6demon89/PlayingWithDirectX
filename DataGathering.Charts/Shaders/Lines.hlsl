// ============================================================================
// File: Lines.hlsl
// Role: Direct3D 11 HLSL GPU shader responsible for rendering all line-based
//       chart types: fast 1px hardware lines (VSLineThin), anti-aliased thick
//       lines (VSLineThick), staircase StepLine (VSStepLine), vertical Stem
//       lollipops (VSStem), and smooth Catmull-Rom Splines (VSSpline), plus
//       solid/dashed/dotted/dash-dot styling in PSLineThick.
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
    // Plot rectangle in physical pixels: (Left, Top, Width, Height).
    float4 ChartRectPx;
    // Render-target dimensions in physical pixels: (Width, Height).
    float2 TargetSize;
    // Desired line stroke thickness in pixels (for BuildSegmentQuad).
    float  LineThickness;
    // Marker size in pixels (unused in Lines.hlsl).
    float  MarkerSize;
    // Main RGBA line color.
    float4 PrimaryColor;
    // Secondary color (unused in Lines.hlsl).
    float4 SecondaryColor;
    // First visible vertex index in Points (computed by CPU O(log N) culling).
    uint   StartIndex;
    // Number of visible points in the current draw window.
    uint   PointCount;
    // Packed bitflags: lower 8 bits (0..7) = spline subdivisions per segment; bits 8..11 = LineStyle (0=Solid,1=Dashed,2=Dotted,3=DashDot).
    uint   StyleFlags;
    // Baseline Y data coordinate used by VSStem to anchor vertical stems.
    float  BaselineY;
    // Bar offset in pixels (unused in Lines.hlsl).
    float  BarOffsetPx;
    // Bar half-width in pixels (unused in Lines.hlsl).
    float  BarHalfWidthPx;
    // Fill opacity (unused in Lines.hlsl).
    float  FillOpacity;
    // Reserved padding float for 16-byte GPU alignment.
    float  ExtraParam;
};

// Shader Resource View (t0): Raw float2(relX, y) data points stored on the GPU.
StructuredBuffer<float2> Points : register(t0);

// Lightweight vertex output for VSLineThin (1px hardware LineStrip).
struct VSThinOut
{
    float4 Pos   : SV_POSITION;
    float4 Color : COLOR0;
};

// Expanded quad vertex output for anti-aliased thick/dashed lines.
struct VSThickOut
{
    // Final clip-space coordinate in GPU NDC (-1..+1).
    float4 Pos      : SV_POSITION;
    // Base RGBA color.
    float4 Color    : COLOR0;
    // Signed perpendicular pixel distance from the line's centerline (used for smooth edge anti-aliasing).
    float  EdgePx   : TEXCOORD0;
    // Half of the desired line thickness in pixels.
    float  HalfW    : TEXCOORD1;
    // Screen-space distance along the line direction, used to draw crisp dashes/dots.
    float  DashPx   : TEXCOORD2;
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

// Fast Vertex Shader for 1-pixel hardware LineStrip rendering (used when rendering huge datasets at max speed).
VSThinOut VSLineThin(uint vid : SV_VertexID)
{
    VSThinOut o;
    // Fetch point directly by vertex ID offset from StartIndex, project to pixels, and convert to NDC.
    float2 p = Points[StartIndex + vid];
    float2 px = DataToPixel(p);
    o.Pos = float4(PixelToNdc(px), 0.0, 1.0);
    o.Color = PrimaryColor;
    return o;
}

// Shared helper that expands a 2D pixel line segment [px0 -> px1] into a 4-vertex camera-facing quad
// with extra anti-aliasing padding and subtle end caps so joins between segments have no gaps.
VSThickOut BuildSegmentQuad(float2 px0, float2 px1, uint vid, float4 color)
{
    VSThickOut o;
    float2 delta = px1 - px0;
    float lenSq = dot(delta, delta);

    // Clamp minimum half-width to 0.5 px and add 0.85 px fringe for smooth anti-aliased edges.
    float halfW = max(0.5, LineThickness * 0.5);
    float extent = halfW + 0.85;

    // Guard against zero-length segments (identical consecutive points) to avoid normalizing a zero vector.
    if (lenSq < 1e-6)
    {
        o.Pos = float4(PixelToNdc(px0), 0.0, 1.0);
        o.Color = color;
        o.EdgePx = extent;
        o.HalfW = halfW;
        o.DashPx = 0.0;
        return o;
    }

    // Compute unit tangent (dir) and perpendicular normal vector rotated 90 degrees.
    float invLen = rsqrt(lenSq);
    float len = lenSq * invLen;
    float2 dir = delta * invLen;
    float2 normal = float2(-dir.y, dir.x);

    // Slightly extend segment ends (up to 1.5 px) to close tiny wedge gaps at sharp corners.
    float endCap = min(halfW * 0.35, 1.5);
    // Select endpoint (0 or 1) and perpendicular side (+1 or -1) from vertex ID (0..3).
    float isEnd = (vid >= 2u) ? 1.0 : 0.0;
    float side = ((vid & 1u) == 0u) ? 1.0 : -1.0;

    float2 basePx = lerp(px0 - dir * endCap, px1 + dir * endCap, isEnd);
    float2 finalPx = basePx + normal * (side * extent);

    o.Pos = float4(PixelToNdc(finalPx), 0.0, 1.0);
    o.Color = color;
    o.EdgePx = side * extent;
    o.HalfW = halfW;
    // Screen-space projected coordinate along line for consistent dashing across segments
    o.DashPx = dot(finalPx, dir);
    return o;
}

// Vertex Shader for standard anti-aliased thick Line charts (1 quad instance per segment).
VSThickOut VSLineThick(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    uint idx = StartIndex + inst;
    float2 px0 = DataToPixel(Points[idx]);
    float2 px1 = DataToPixel(Points[idx + 1u]);
    return BuildSegmentQuad(px0, px1, vid, PrimaryColor);
}

// Vertex Shader for StepLine (staircase) charts.
// Emits 2 instances per data interval: even instances draw the horizontal tread, odd instances draw the vertical riser.
VSThickOut VSStepLine(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    uint seg = inst >> 1u;
    uint isVertical = inst & 1u;
    uint idx = StartIndex + seg;
    float2 d0 = Points[idx];
    float2 d1 = Points[idx + 1u];

    // Even instance: (d0.x, d0.y) -> (d1.x, d0.y). Odd instance: (d1.x, d0.y) -> (d1.x, d1.y).
    float2 px0 = DataToPixel(isVertical == 0u ? d0 : float2(d1.x, d0.y));
    float2 px1 = DataToPixel(isVertical == 0u ? float2(d1.x, d0.y) : d1);
    return BuildSegmentQuad(px0, px1, vid, PrimaryColor);
}

// Vertex Shader for Stem (lollipop) charts: draws a vertical line from BaselineY up/down to each data point.
VSThickOut VSStem(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    float2 d = Points[StartIndex + inst];
    float2 px0 = DataToPixel(float2(d.x, BaselineY));
    float2 px1 = DataToPixel(d);
    return BuildSegmentQuad(px0, px1, vid, PrimaryColor);
}

// Evaluates a smooth cubic Catmull-Rom spline at parameter t in [0..1] between p1 and p2,
// using neighbor points p0 and p3 to determine entry and exit tangents.
float2 EvalCatmullRom(float2 p0, float2 p1, float2 p2, float2 p3, float t)
{
    float t2 = t * t;
    float t3 = t2 * t;
    return 0.5 * (
        (2.0 * p1) +
        (-p0 + p2) * t +
        (2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3) * t2 +
        (-p0 + 3.0 * p1 - 3.0 * p2 + p3) * t3);
}

// Vertex Shader for smooth Spline charts: subdivides each interval into `subs` small curve quads on the GPU.
VSThickOut VSSpline(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    // Unpack subdivision count from the lower 8 bits of StyleFlags.
    uint subs = max(1u, StyleFlags & 0xFFu);
    uint seg = inst / subs;
    uint sub = inst % subs;

    // Clamp neighbor indices [i0, i1, i2, i3] safely within the visible window [StartIndex .. StartIndex + PointCount - 1].
    uint maxIdx = StartIndex + PointCount - 1u;
    uint i1 = min(StartIndex + seg, maxIdx);
    uint i2 = min(i1 + 1u, maxIdx);
    uint i0 = (i1 > StartIndex) ? (i1 - 1u) : i1;
    uint i3 = min(i2 + 1u, maxIdx);

    float2 p0 = Points[i0];
    float2 p1 = Points[i1];
    float2 p2 = Points[i2];
    float2 p3 = Points[i3];

    // Evaluate start (t0) and end (t1) of this sub-segment along the Catmull-Rom curve.
    float invSubs = 1.0 / (float)subs;
    float t0 = (float)sub * invSubs;
    float t1 = (float)(sub + 1u) * invSubs;

    float2 px0 = DataToPixel(EvalCatmullRom(p0, p1, p2, p3, t0));
    float2 px1 = DataToPixel(EvalCatmullRom(p0, p1, p2, p3, t1));
    return BuildSegmentQuad(px0, px1, vid, PrimaryColor);
}

// Pixel Shader for thick lines: computes smooth edge anti-aliasing and applies Dashed/Dotted/DashDot patterns.
float4 PSLineThick(VSThickOut input) : SV_TARGET
{
    // Compute signed-distance anti-aliasing alpha falloff across the edge fringe.
    float dist = abs(input.EdgePx);
    float aa = 1.0 - smoothstep(input.HalfW - 0.45, input.HalfW + 0.75, dist);

    // Extract LineStyle (bits 8..11) from StyleFlags and mask alpha along DashPx for non-solid lines.
    uint lineStyle = (StyleFlags >> 8u) & 0xFu;
    if (lineStyle == 1u) // Dashed
    {
        // 14-pixel cycle: 62% visible dash, 38% transparent gap.
        float m = frac(input.DashPx / 14.0);
        aa *= step(m, 0.62);
    }
    else if (lineStyle == 2u) // Dotted
    {
        // 7-pixel cycle: 38% dot, 62% gap.
        float m = frac(input.DashPx / 7.0);
        aa *= step(m, 0.38);
    }
    else if (lineStyle == 3u) // DashDot
    {
        // 20-pixel cycle: long dash (0..0.50), gap, short dot (0.66..0.80), gap.
        float m = frac(input.DashPx / 20.0);
        aa *= (m < 0.50 || (m > 0.66 && m < 0.80)) ? 1.0 : 0.0;
    }

    // Multiply vertex color alpha by anti-alias/dash mask and discard nearly invisible fragments via clip().
    float alpha = input.Color.a * aa;
    clip(alpha - 0.004);
    return float4(input.Color.rgb, alpha);
}

