cbuffer ChartCB : register(b0)
{
    float2 DataMin;        // xy
    float2 DataMax;        // xy
    float4 ChartRectPx;    // left, top, width, height
    float2 TargetSize;     // width, height
    float2 _pad;
    float4 LineColor;      // rgba (also used by PS)
    float4 GridColor;      // rgba (not used by VS)
};
struct VSIn { float2 Pos : POSITION; uint vid : SV_VertexID; };
struct VSOut { float4 Pos : SV_Position; float4 Color : COLOR0; };
VSOut main(VSIn input)
{
    VSOut o;
    float2 dMin = DataMin;
    float2 dMax = DataMax;
    float2 normalized = saturate((input.Pos - dMin) / max(dMax - dMin, float2(1e-6, 1e-6)));
    float2 px;
    px.x = ChartRectPx.x + normalized.x * ChartRectPx.z;
    px.y = ChartRectPx.y + (1.0 - normalized.y) * ChartRectPx.w;
    float2 ndc;
    ndc.x = (px.x / TargetSize.x) * 2.0 - 1.0;
    ndc.y = 1.0 - (px.y / TargetSize.y) * 2.0;
    o.Pos = float4(ndc, 0.0, 1.0);
    o.Color = LineColor;
    return o;
}