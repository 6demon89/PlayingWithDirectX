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

StructuredBuffer<float2> Points    : register(t0);
StructuredBuffer<float>  LowValues : register(t1);

struct VSAreaOut
{
    float4 Pos   : SV_POSITION;
    float4 Color : COLOR0;
    float  Grad  : TEXCOORD0;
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

VSAreaOut VSArea(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    VSAreaOut o;
    uint idx = StartIndex + inst;
    float2 d0 = Points[idx];
    float2 d1 = Points[idx + 1u];

    float2 px0 = DataToPixel(d0);
    float2 px1 = DataToPixel(d1);
    float baseY = DataToPixel(float2(d0.x, BaselineY)).y;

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

VSAreaOut VSStepArea(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    VSAreaOut o;
    uint idx = StartIndex + inst;
    float2 d0 = Points[idx];
    float2 d1 = Points[idx + 1u];

    float2 px0 = DataToPixel(d0);
    float2 px1 = DataToPixel(float2(d1.x, d0.y));
    float baseY = DataToPixel(float2(d0.x, BaselineY)).y;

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

VSAreaOut VSRangeBand(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    VSAreaOut o;
    uint idx = StartIndex + inst;
    float2 d0 = Points[idx];
    float2 d1 = Points[idx + 1u];
    float low0 = LowValues[idx];
    float low1 = LowValues[idx + 1u];

    float2 top0 = DataToPixel(d0);
    float2 bot0 = DataToPixel(float2(d0.x, low0));
    float2 top1 = DataToPixel(d1);
    float2 bot1 = DataToPixel(float2(d1.x, low1));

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

float4 PSArea(VSAreaOut input) : SV_TARGET
{
    float fade = lerp(FillOpacity, FillOpacity * 0.05, saturate(input.Grad));
    return float4(input.Color.rgb, input.Color.a * fade);
}

