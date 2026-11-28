cbuffer ChartCB : register(b0)
{
    float2 DataMin;
    float2 DataMax;
    float4 ChartRectPx;
    float2 TargetSize;
    float  LineThickness;
    float  MarkerSize;
    float4 PrimaryColor;
    float4 SecondaryColor;
    uint   StartIndex;
    uint   PointCount;
    uint   StyleFlags;
    float  BaselineY;
    float  BarOffsetPx;
    float  BarHalfWidthPx;
    float  FillOpacity;
    float  ExtraParam;
};

StructuredBuffer<float2> Points : register(t0);

struct VSThinOut
{
    float4 Pos   : SV_POSITION;
    float4 Color : COLOR0;
};

struct VSThickOut
{
    float4 Pos      : SV_POSITION;
    float4 Color    : COLOR0;
    float  EdgePx   : TEXCOORD0;
    float  HalfW    : TEXCOORD1;
    float  DashPx   : TEXCOORD2;
};

float2 DataToPixel(float2 p)
{
    float2 range = max(DataMax - DataMin, float2(1e-6, 1e-6));
    float2 norm = (p - DataMin) / range;
    return ChartRectPx.xy + float2(norm.x, 1.0 - norm.y) * ChartRectPx.zw;
}

float2 PixelToNdc(float2 px)
{
    return float2(
        (px.x / TargetSize.x) * 2.0 - 1.0,
        1.0 - (px.y / TargetSize.y) * 2.0);
}

VSThinOut VSLineThin(uint vid : SV_VertexID)
{
    VSThinOut o;
    float2 p = Points[StartIndex + vid];
    float2 px = DataToPixel(p);
    o.Pos = float4(PixelToNdc(px), 0.0, 1.0);
    o.Color = PrimaryColor;
    return o;
}

VSThickOut BuildSegmentQuad(float2 px0, float2 px1, uint vid, float4 color)
{
    VSThickOut o;
    float2 delta = px1 - px0;
    float lenSq = dot(delta, delta);

    float halfW = max(0.5, LineThickness * 0.5);
    float extent = halfW + 0.85;

    if (lenSq < 1e-6)
    {
        o.Pos = float4(PixelToNdc(px0), 0.0, 1.0);
        o.Color = color;
        o.EdgePx = extent;
        o.HalfW = halfW;
        o.DashPx = 0.0;
        return o;
    }

    float invLen = rsqrt(lenSq);
    float len = lenSq * invLen;
    float2 dir = delta * invLen;
    float2 normal = float2(-dir.y, dir.x);

    float endCap = min(halfW * 0.35, 1.5);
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

VSThickOut VSLineThick(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    uint idx = StartIndex + inst;
    float2 px0 = DataToPixel(Points[idx]);
    float2 px1 = DataToPixel(Points[idx + 1u]);
    return BuildSegmentQuad(px0, px1, vid, PrimaryColor);
}

VSThickOut VSStepLine(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    uint seg = inst >> 1u;
    uint isVertical = inst & 1u;
    uint idx = StartIndex + seg;
    float2 d0 = Points[idx];
    float2 d1 = Points[idx + 1u];

    float2 px0 = DataToPixel(isVertical == 0u ? d0 : float2(d1.x, d0.y));
    float2 px1 = DataToPixel(isVertical == 0u ? float2(d1.x, d0.y) : d1);
    return BuildSegmentQuad(px0, px1, vid, PrimaryColor);
}

VSThickOut VSStem(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    float2 d = Points[StartIndex + inst];
    float2 px0 = DataToPixel(float2(d.x, BaselineY));
    float2 px1 = DataToPixel(d);
    return BuildSegmentQuad(px0, px1, vid, PrimaryColor);
}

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

VSThickOut VSSpline(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    uint subs = max(1u, StyleFlags & 0xFFu);
    uint seg = inst / subs;
    uint sub = inst % subs;

    uint maxIdx = StartIndex + PointCount - 1u;
    uint i1 = min(StartIndex + seg, maxIdx);
    uint i2 = min(i1 + 1u, maxIdx);
    uint i0 = (i1 > StartIndex) ? (i1 - 1u) : i1;
    uint i3 = min(i2 + 1u, maxIdx);

    float2 p0 = Points[i0];
    float2 p1 = Points[i1];
    float2 p2 = Points[i2];
    float2 p3 = Points[i3];

    float invSubs = 1.0 / (float)subs;
    float t0 = (float)sub * invSubs;
    float t1 = (float)(sub + 1u) * invSubs;

    float2 px0 = DataToPixel(EvalCatmullRom(p0, p1, p2, p3, t0));
    float2 px1 = DataToPixel(EvalCatmullRom(p0, p1, p2, p3, t1));
    return BuildSegmentQuad(px0, px1, vid, PrimaryColor);
}

float4 PSLineThick(VSThickOut input) : SV_TARGET
{
    float dist = abs(input.EdgePx);
    float aa = 1.0 - smoothstep(input.HalfW - 0.45, input.HalfW + 0.75, dist);

    uint lineStyle = (StyleFlags >> 8u) & 0xFu;
    if (lineStyle == 1u) // Dashed
    {
        float m = frac(input.DashPx / 14.0);
        aa *= step(m, 0.62);
    }
    else if (lineStyle == 2u) // Dotted
    {
        float m = frac(input.DashPx / 7.0);
        aa *= step(m, 0.38);
    }
    else if (lineStyle == 3u) // DashDot
    {
        float m = frac(input.DashPx / 20.0);
        aa *= (m < 0.50 || (m > 0.66 && m < 0.80)) ? 1.0 : 0.0;
    }

    float alpha = input.Color.a * aa;
    clip(alpha - 0.004);
    return float4(input.Color.rgb, alpha);
}

