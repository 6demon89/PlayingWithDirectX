cbuffer ChartCB : register(b0)
{
    float2 DataMin;
    float2 DataMax;
    float4 ChartRectPx;
    float2 TargetSize;
    float2 _pad;
    float4 LineColor;
    float4 GridColor;
    float LineThickness;
    float3 _linePad;
};

struct VSIn
{
    float2 Pos : POSITION;
};

struct VSOut
{
    float4 Pos : SV_POSITION;
    float4 Color : COLOR0;
};

VSOut main(VSIn input)
{
    VSOut output;
    float2 range = max(DataMax - DataMin, float2(1e-6, 1e-6));
    float2 normalized = (input.Pos - DataMin) / range;
    float2 pixel = ChartRectPx.xy + float2(normalized.x, 1.0 - normalized.y) * ChartRectPx.zw;
    float2 ndc = float2(pixel.x / TargetSize.x * 2.0 - 1.0, 1.0 - pixel.y / TargetSize.y * 2.0);
    output.Pos = float4(ndc, 0.0, 1.0);
    output.Color = LineColor;
    return output;
}
