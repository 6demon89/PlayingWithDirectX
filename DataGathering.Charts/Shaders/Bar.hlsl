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

struct VSBarOut
{
    float4 Pos   : SV_POSITION;
    float4 Color : COLOR0;
    float2 Uv    : TEXCOORD0;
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

VSBarOut VSBar(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    VSBarOut o;
    float2 d = Points[StartIndex + inst];
    float2 topPx = DataToPixel(d);
    float baseY = DataToPixel(float2(d.x, BaselineY)).y;

    float cx = topPx.x + BarOffsetPx;
    float halfW = max(0.75, BarHalfWidthPx);
    float y0 = min(topPx.y, baseY);
    float y1 = max(topPx.y, baseY);
    if (y1 - y0 < 1.0)
        y0 = y1 - 1.0;

    float x = (vid >= 2u) ? (cx + halfW) : (cx - halfW);
    float y = ((vid & 1u) == 0u) ? y0 : y1;
    float u = (vid >= 2u) ? 1.0 : 0.0;
    float v = ((vid & 1u) == 0u) ? 0.0 : 1.0;

    o.Pos = float4(PixelToNdc(float2(x, y)), 0.0, 1.0);
    o.Color = PrimaryColor;
    o.Uv = float2(u, v);
    return o;
}

float4 PSBar(VSBarOut input) : SV_TARGET
{
    float shade = lerp(1.10, 0.78, saturate(input.Uv.y));
    float3 rgb = saturate(input.Color.rgb * shade);
    return float4(rgb, input.Color.a * FillOpacity);
}

