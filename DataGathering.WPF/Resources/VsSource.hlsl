cbuffer ChartCB : register(b0)
{
    float2 DataMin;
    float2 DataMax;
    float4 ChartRectPx;
    float2 TargetSize;
    float2 pad;
    float4 LineColor;
    float4 GridColor;
    float4 padding2;
};

struct VS_IN
{
    float2 pos : POSITION;
    float sender : SENDERID; // float not int
};

struct VS_OUT
{
    float4 pos : SV_POSITION;
};

VS_OUT main(VS_IN input)
{
    VS_OUT output;

    float2 norm = (input.pos - DataMin) / (DataMax - DataMin);
    float2 px;
    px.x = ChartRectPx.x + norm.x * ChartRectPx.z;
    px.y = ChartRectPx.y + (1 - norm.y) * ChartRectPx.w;

    float2 ndc;
    ndc.x = (px.x / TargetSize.x) * 2 - 1;
    ndc.y = (px.y / TargetSize.y) * 2 - 1;

    output.pos = float4(ndc, 0, 1);
    return output;
}


// cbuffer ChartCB : register(b0)
// {
//     float2 DataMin;        // xy
//     float2 DataMax;        // xy
//     float4 ChartRectPx;    // left, top, width, height
//     float2 TargetSize;     // width, height
//     float2 _pad;
//     float4 LineColor;      // rgba (also used by PS)
//     float4 GridColor;      // rgba (not used by VS)
// };

// struct VSIn { float2 Pos : POSITION; uint vid : SV_VertexID; };

// struct VSOut { float4 Pos : SV_Position; float4 Color : COLOR0; };

// VSOut main(VSIn input)
// {
//     VSOut o;
//     float2 dMin = DataMin;
//     float2 dMax = DataMax;
//     float2 normalized = saturate((input.Pos - dMin) / max(dMax - dMin, float2(1e-6, 1e-6)));
//     float2 px;
//     px.x = ChartRectPx.x + normalized.x * ChartRectPx.z;
//     px.y = ChartRectPx.y + (1.0 - normalized.y) * ChartRectPx.w;
//     float2 ndc;
//     ndc.x = (px.x / TargetSize.x) * 2.0 - 1.0;
//     ndc.y = 1.0 - (px.y / TargetSize.y) * 2.0;
//     o.Pos = float4(ndc, 0.0, 1.0);
//     o.Color = LineColor;
//     return o;
// }