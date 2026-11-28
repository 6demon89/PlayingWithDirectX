using System.Numerics;
using System.Runtime.InteropServices;

namespace DataGathering.Charts.Rendering;

/// <summary>
/// 112-byte (7 x 16-byte) constant buffer shared across all D3D11 chart shaders.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ChartConstantBuffer
{
    public Vector2 DataMin;
    public Vector2 DataMax;
    public Vector4 ChartRectPx;
    public Vector2 TargetSize;
    public float LineThickness;
    public float MarkerSize;
    public Vector4 PrimaryColor;
    public Vector4 SecondaryColor;
    public uint StartIndex;
    public uint PointCount;
    public uint StyleFlags;
    public float BaselineY;
    public float BarOffsetPx;
    public float BarHalfWidthPx;
    public float FillOpacity;
    public float ExtraParam;

    public const int SizeInBytes = 112;
}

