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
struct PSIn { float4 Pos : SV_Position; float4 Color : COLOR0; };
float4 main(PSIn input) : SV_Target
{
    return input.Color;
}