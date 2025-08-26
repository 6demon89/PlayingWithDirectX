// GsThickLine.hlsl
struct VSOutput
{
    float4 Position : SV_POSITION;
};

struct GSOutput
{
    float4 Position : SV_POSITION;
};

cbuffer LineThickness : register(b0)
{
    float Thickness;
    float3 Padding; // Padding to ensure 16-byte alignment
};

[maxvertexcount(4)]
void main(line VSOutput input[2], inout TriangleStream<GSOutput> output)
{
    // Convert to screen coordinates
    float2 p0 = input[0].Position.xy / input[0].Position.w;
    float2 p1 = input[1].Position.xy / input[1].Position.w;
    
    float2 dir = normalize(p1 - p0);
    float2 normal = float2(-dir.y, dir.x) * Thickness / 1000.0f; // Adjust scaling as needed
    
    GSOutput v0, v1, v2, v3;
    
    v0.Position = float4((p0 + normal) * input[0].Position.w, input[0].Position.zw);
    v1.Position = float4((p0 - normal) * input[0].Position.w, input[0].Position.zw);
    v2.Position = float4((p1 + normal) * input[1].Position.w, input[1].Position.zw);
    v3.Position = float4((p1 - normal) * input[1].Position.w, input[1].Position.zw);
    
    output.Append(v0);
    output.Append(v1);
    output.Append(v3);
    output.Append(v2);
    
    output.RestartStrip();
}