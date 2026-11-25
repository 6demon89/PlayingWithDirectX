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

struct VSScatterOut
{
    float4 Pos     : SV_POSITION;
    float4 Color   : COLOR0;
    float2 LocalPx : TEXCOORD0;
    float  Radius  : TEXCOORD1;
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

VSScatterOut VSScatter(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    VSScatterOut o;
    float2 centerPx = DataToPixel(Points[StartIndex + inst]);
    float r = max(1.0, MarkerSize);
    float extent = r + 1.25;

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

float SdEquilateralTriangle(float2 p, float r)
{
    const float k = 1.7320508;
    p.x = abs(p.x) - r;
    p.y = -p.y + r / k;
    if (p.x + k * p.y > 0.0)
        p = float2(p.x - k * p.y, -k * p.x - p.y) * 0.5;
    p.x -= clamp(p.x, -2.0 * r, 0.0);
    return -length(p) * sign(p.y);
}

float4 PSScatter(VSScatterOut input) : SV_TARGET
{
    float2 p = input.LocalPx;
    float r = input.Radius;
    uint shape = StyleFlags & 0xFu;
    float d;

    if (shape == 0u) // Circle
    {
        d = length(p) - r;
    }
    else if (shape == 1u) // Square
    {
        float2 q = abs(p) - r * 0.85;
        d = max(q.x, q.y);
    }
    else if (shape == 2u) // Diamond
    {
        d = (abs(p.x) + abs(p.y)) * 0.70710678 - r * 0.85;
    }
    else if (shape == 3u) // Triangle
    {
        d = SdEquilateralTriangle(p, r * 0.95);
    }
    else if (shape == 4u) // Cross
    {
        float arm = max(1.0, r * 0.30);
        float d1 = max(abs(p.x) - arm, abs(p.y) - r);
        float d2 = max(abs(p.y) - arm, abs(p.x) - r);
        d = min(d1, d2);
    }
    else // Ring (5)
    {
        float stroke = max(1.0, r * 0.28);
        d = abs(length(p) - (r - stroke * 0.5)) - stroke * 0.5;
    }

    float aa = 1.0 - smoothstep(-0.65, 0.75, d);
    float alpha = input.Color.a * aa;
    clip(alpha - 0.004);
    return float4(input.Color.rgb, alpha);
}

