cbuffer ChartCB : register(b0)
{
    float2 DataMin;
    float2 DataMax;
    float4 ChartRectPx;
    float2 TargetSize;
    float2 _pad;
    float4 LineColor;
    float4 GridColor;
};
struct VSIn { float2 Pos : POSITION; uint vid : SV_VertexID; };
struct VSOut { float4 Pos : SV_Position; float4 Color : COLOR0; };
VSOut main(VSIn input)
{
    VSOut o;
    // 'Pos' is already in pixel space for grid lines (we prebuild them in px)
    float2 px = input.Pos;
    float2 ndc;
    ndc.x = (px.x / TargetSize.x) * 2.0 - 1.0;
    ndc.y = 1.0 - (px.y / TargetSize.y) * 2.0;
    o.Pos = float4(ndc, 0.0, 1.0);
    o.Color = GridColor;
    return o;
}