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

struct VSOut
{
    float4 Pos : SV_POSITION;
    float4 Color : COLOR0;
};

struct GSOut
{
    float4 Pos : SV_POSITION;
    float4 Color : COLOR0;
    float Edge : TEXCOORD0;
};

[maxvertexcount(4)]
void main(line VSOut input[2], inout TriangleStream<GSOut> stream)
{
    float2 p0 = input[0].Pos.xy / input[0].Pos.w;
    float2 p1 = input[1].Pos.xy / input[1].Pos.w;
    float2 pixelScale = float2(TargetSize.x, -TargetSize.y) * 0.5;
    float2 deltaPixels = (p1 - p0) * pixelScale;
    float lengthSquared = dot(deltaPixels, deltaPixels);
    if (lengthSquared < 1e-8)
        return;

    float2 normalPixels = float2(-deltaPixels.y, deltaPixels.x) * rsqrt(lengthSquared);
    float2 offsetNdc = normalPixels * (LineThickness / TargetSize);
    offsetNdc.y *= -1.0;

    GSOut v0, v1, v2, v3;
    v0.Pos = float4(p0 + offsetNdc, input[0].Pos.z / input[0].Pos.w, 1.0);
    v1.Pos = float4(p0 - offsetNdc, input[0].Pos.z / input[0].Pos.w, 1.0);
    v2.Pos = float4(p1 + offsetNdc, input[1].Pos.z / input[1].Pos.w, 1.0);
    v3.Pos = float4(p1 - offsetNdc, input[1].Pos.z / input[1].Pos.w, 1.0);
    v0.Color = input[0].Color;
    v0.Edge = 1.0;
    v1.Color = input[0].Color;
    v1.Edge = -1.0;
    v2.Color = input[1].Color;
    v2.Edge = 1.0;
    v3.Color = input[1].Color;
    v3.Edge = -1.0;

    stream.Append(v0);
    stream.Append(v1);
    stream.Append(v3);
    stream.Append(v2);
    stream.RestartStrip();
}
