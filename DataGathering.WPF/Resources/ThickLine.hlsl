cbuffer ChartCB : register(b0)
{
    float2 DataMin;
    float2 DataMax;
    float4 ChartRectPx;
    float2 TargetSize;
    float2 _pad;
    float4 LineColor;
    float4 GridColor;

    float LineThickness; // <-- Add this
};

struct VSIn
{
    float2 P0 : POSITION; // Line start
    float2 P1 : TEXCOORD0; // Line end
    float Side : TEXCOORD1; // -1 or +1 (left/right offset)
};

struct VSOut
{
    float4 Pos : SV_Position;
    float4 Color : COLOR0;
};

VSOut mainVS(VSIn input)
{
    VSOut o;

    // Convert pixel coords to NDC
    float2 pxToNdc = float2(2.0 / TargetSize.x, -2.0 / TargetSize.y);

    float2 p0 = input.P0;
    float2 p1 = input.P1;

    // Direction of the line
    float2 dir = normalize(p1 - p0);

    // Perpendicular vector
    float2 normal = float2(-dir.y, dir.x);

    // Offset in pixels
    float2 offsetPx = normal * (LineThickness * 0.5) * input.Side;

    // Apply offset
    float2 finalPx = p0 + offsetPx;

    // Convert to NDC
    float2 finalNdc = float2(
        finalPx.x * pxToNdc.x - 1.0,
        finalPx.y * pxToNdc.y + 1.0
    );

    o.Pos = float4(finalNdc, 0.0, 1.0);
    o.Color = LineColor;

    return o;
}
