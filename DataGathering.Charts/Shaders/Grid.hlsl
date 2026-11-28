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

struct VSIn
{
    float2 Pos : POSITION;
};

struct VSOut
{
    float4 Pos   : SV_POSITION;
    float4 Color : COLOR0;
};

VSOut VSGrid(VSIn input)
{
    VSOut o;
    float2 ndc = float2(
        (input.Pos.x / TargetSize.x) * 2.0 - 1.0,
        1.0 - (input.Pos.y / TargetSize.y) * 2.0);
    o.Pos = float4(ndc, 0.0, 1.0);
    o.Color = SecondaryColor;
    return o;
}

float4 PSColor(VSOut input) : SV_TARGET
{
    return input.Color;
}

