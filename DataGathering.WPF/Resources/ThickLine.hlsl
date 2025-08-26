cbuffer ChartCB : register(b0)
{
    float2 DataMin;        // data-space min
    float2 DataMax;        // data-space max
    float4 ChartRectPx;    // L, T, W, H in pixels
    float2 TargetSize;     // backbuffer size in px
    float2 _pad0;
    float4 GlobalColor;    // used if UseVertexColor == 0
    float4 GridColor;      // unused here
    float2 ThicknessAA;    // x = ThicknessPx, y = AAWidthPx
    float2 _pad1;
    uint UseVertexColor;   // 1 = use per-vertex color, 0 = GlobalColor
    uint _padU0, _padU1, _padU2;
};

struct CornerVSIn
{
    float2 Corner  : CORNER;   // (t, side): t in {0,1}, side in {-1,+1}
};

struct SegmentInstance
{
    float2 P0     : P0;        // data-space
    float2 P1     : P1;        // data-space
    float4 C0     : C0;        // color at P0
    float4 C1     : C1;        // color at P1
};

struct VSOut
{
    float4 Pos    : SV_Position;
    float4 Color  : COLOR0;
    float  Edge   : EDGE;      // signed edge coord for AA
    float2 TgtWH  : TEXCOORD1; // pass TargetSize if needed
};

float2 DataToPx(float2 d)
{
    float2 norm = saturate((d - DataMin) / max(DataMax - DataMin, float2(1e-6, 1e-6)));
    float2 px;
    px.x = ChartRectPx.x + norm.x * ChartRectPx.z;
    px.y = ChartRectPx.y + (1.0 - norm.y) * ChartRectPx.w;
    return px;
}

float4 PxToSV(float2 px)
{
    float2 ndc;
    ndc.x = (px.x / TargetSize.x) * 2.0 - 1.0;
    ndc.y = 1.0 - (px.y / TargetSize.y) * 2.0;
    return float4(ndc, 0.0, 1.0);
}

VSOut VSMain(CornerVSIn vin, SegmentInstance inst)
{
    VSOut o;

    // Transform segment endpoints to pixel space
    float2 p0 = DataToPx(inst.P0);
    float2 p1 = DataToPx(inst.P1);

    // Build tangent/normal in pixel space
    float2 dir = p1 - p0;
    float len = max(length(dir), 1e-6);
    float2 t = dir / len;
    float2 n = float2(-t.y, t.x);

    // Extrusion setup
    float thickness = ThicknessAA.x; // px
    float aa = ThicknessAA.y;        // px
    float halfW = 0.5 * thickness;
    float halfWAA = halfW + aa;

    // Corner encoding: vin.Corner.x = t in {0,1}, vin.Corner.y = side in {-1,+1}
    float tt   = vin.Corner.x;
    float side = vin.Corner.y;

    // Point on centerline + extrude along normal
    float2 center = lerp(p0, p1, tt);
    float2 pxPos  = center + n * side * halfWAA;

    // Signed edge coordinate (in pixels): -halfWAA..+halfWAA
    // Edges are at +/-halfW ; AA fades in region [halfW, halfWAA]
    float edge = side * halfWAA;

    o.Pos   = PxToSV(pxPos);
    o.Color = (UseVertexColor != 0) ? lerp(inst.C0, inst.C1, tt) : GlobalColor;
    o.Edge  = edge;
    o.TgtWH = TargetSize;
    return o;
}

float4 PSMain(VSOut input) : SV_Target
{
    // Reconstruct coverage for smooth edges
    float thickness = ThicknessAA.x;
    float aa = ThicknessAA.y;
    float halfW = 0.5 * thickness;
    float halfWAA = halfW + aa;

    // Distance from real edge in px: |edge| - halfW
    float distFromEdge = abs(input.Edge) - halfW;

    // Alpha ramp: dist <= 0 → 1, dist >= aa → 0
    float alpha = saturate(1.0 - saturate(distFromEdge / max(aa, 1e-6)));

    return float4(input.Color.rgb, input.Color.a * alpha);
}
