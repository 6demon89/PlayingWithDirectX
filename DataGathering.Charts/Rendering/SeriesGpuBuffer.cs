using DataGathering.Charts.MathUtils;
using DataGathering.Charts.Models;
using System.Numerics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DataGathering.Charts.Rendering;

/// <summary>
/// Holds raw, unaggregated GPU StructuredBuffer&lt;float2&gt; + SRV (plus optional LowValues SRV for RangeBand)
/// alongside cache-friendly CPU SoA mirrors for O(log N) frustum culling, hover hit-testing, and auto-fit Y.
/// Zero decimation, zero mipmaps, zero aggregation: every single raw vertex is uploaded and rendered directly.
/// </summary>
public sealed class SeriesGpuBuffer : IDisposable
{
    public const int PointStrideBytes = sizeof(float) * 2;

    public ID3D11Buffer PointsBuffer { get; private set; }
    public ID3D11ShaderResourceView PointsSrv { get; private set; }

    public ID3D11Buffer? LowValuesBuffer { get; private set; }
    public ID3D11ShaderResourceView? LowValuesSrv { get; private set; }

    public int Count { get; private set; }
    public int Capacity { get; private set; }
    public bool IsSortedByX { get; private set; }

    public double[] RawAbsX { get; private set; }
    public float[] RawRelativeX { get; private set; }
    public float[] RawY { get; private set; }
    public float[]? RawYLow { get; private set; }

    public ChartSeries? BoundSeries { get; set; }

    private SeriesGpuBuffer(
        ID3D11Buffer pointsBuffer,
        ID3D11ShaderResourceView pointsSrv,
        int count,
        int capacity,
        double[] rawAbsX,
        float[] rawRelativeX,
        float[] rawY,
        bool isSortedByX,
        ID3D11Buffer? lowBuffer = null,
        ID3D11ShaderResourceView? lowSrv = null,
        float[]? rawYLow = null)
    {
        PointsBuffer = pointsBuffer;
        PointsSrv = pointsSrv;
        Count = count;
        Capacity = capacity;
        RawAbsX = rawAbsX;
        RawRelativeX = rawRelativeX;
        RawY = rawY;
        IsSortedByX = isSortedByX;
        LowValuesBuffer = lowBuffer;
        LowValuesSrv = lowSrv;
        RawYLow = rawYLow;
    }

    public static int ComputeCapacity(int count) =>
        Math.Max(256, count > int.MaxValue / 2 ? count : count + Math.Max(256, count / 2));

    public static SeriesGpuBuffer CreateFromItems(
        ID3D11Device device,
        ID3D11DeviceContext context,
        IReadOnlyList<ChartItem> items,
        double xOrigin)
    {
        int count = items.Count;
        int capacity = ComputeCapacity(count);
        CreateStructuredBuffer(device, capacity, PointStrideBytes, out var buffer, out var srv);

        var absX = new double[capacity];
        var relX = new float[capacity];
        var rawY = new float[capacity];
        bool sorted = true;

        WriteItems(context, buffer, items, xOrigin, MapMode.WriteDiscard, absX, relX, rawY, ref sorted, 0);
        return new SeriesGpuBuffer(buffer, srv, count, capacity, absX, relX, rawY, sorted);
    }

    public static SeriesGpuBuffer CreateFromSeries(
        ID3D11Device device,
        ID3D11DeviceContext context,
        ChartSeries series,
        double xOrigin)
    {
        int count = series.Count;
        int capacity = ComputeCapacity(count);
        CreateStructuredBuffer(device, capacity, PointStrideBytes, out var buffer, out var srv);

        var absX = new double[capacity];
        var relX = new float[capacity];
        var rawY = new float[capacity];
        bool sorted = true;

        WriteSpans(context, buffer, series.XSpan, series.YSpan, xOrigin, MapMode.WriteDiscard, absX, relX, rawY, ref sorted, 0);

        ID3D11Buffer? lowBuf = null;
        ID3D11ShaderResourceView? lowSrv = null;
        float[]? rawYLow = null;
        if (series.HasLowValues)
        {
            CreateStructuredBuffer(device, capacity, sizeof(float), out lowBuf, out lowSrv);
            rawYLow = new float[capacity];
            WriteLowSpan(context, lowBuf, series.YLowSpan, MapMode.WriteDiscard, rawYLow, 0);
        }

        return new SeriesGpuBuffer(buffer, srv, count, capacity, absX, relX, rawY, sorted, lowBuf, lowSrv, rawYLow)
        {
            BoundSeries = series
        };
    }

    public void AppendItems(
        ID3D11Device device,
        ID3D11DeviceContext context,
        IReadOnlyList<ChartItem> appended,
        double xOrigin)
    {
        if (appended.Count == 0)
            return;

        int required = checked(Count + appended.Count);
        if (required <= Capacity)
        {
            bool sorted = IsSortedByX;
            WriteItems(context, PointsBuffer, appended, xOrigin, MapMode.WriteNoOverwrite, RawAbsX, RawRelativeX, RawY, ref sorted, Count);
            Count = required;
            IsSortedByX = sorted;
            return;
        }

        // Grow GPU buffer and CPU mirrors without re-scanning external collections
        int newCap = ComputeCapacity(required);
        CreateStructuredBuffer(device, newCap, PointStrideBytes, out var nextBuf, out var nextSrv);

        var nextAbsX = new double[newCap];
        var nextRelX = new float[newCap];
        var nextY = new float[newCap];
        Array.Copy(RawAbsX, nextAbsX, Count);
        Array.Copy(RawRelativeX, nextRelX, Count);
        Array.Copy(RawY, nextY, Count);

        bool nextSorted = IsSortedByX;
        var mapped = context.Map(nextBuf, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            float* dst = (float*)mapped.DataPointer;
            for (int i = 0; i < Count; i++)
            {
                *dst++ = nextRelX[i];
                *dst++ = nextY[i];
            }

            float prevX = Count > 0 ? nextRelX[Count - 1] : float.NegativeInfinity;
            for (int i = 0; i < appended.Count; i++)
            {
                ChartItem item = appended[i];
                float rx = (float)(item.XValue - xOrigin);
                if (rx < prevX) nextSorted = false;
                prevX = rx;
                int idx = Count + i;
                nextAbsX[idx] = item.XValue;
                nextRelX[idx] = rx;
                nextY[idx] = item.YValue;
                *dst++ = rx;
                *dst++ = item.YValue;
            }
        }
        context.Unmap(nextBuf, 0);

        PointsSrv.Dispose();
        PointsBuffer.Dispose();
        PointsBuffer = nextBuf;
        PointsSrv = nextSrv;
        RawAbsX = nextAbsX;
        RawRelativeX = nextRelX;
        RawY = nextY;
        Capacity = newCap;
        Count = required;
        IsSortedByX = nextSorted;
    }

    public void AppendSpans(
        ID3D11Device device,
        ID3D11DeviceContext context,
        ReadOnlySpan<double> xs,
        ReadOnlySpan<float> ys,
        ReadOnlySpan<float> yLows,
        double xOrigin)
    {
        if (xs.Length == 0)
            return;

        int required = checked(Count + xs.Length);
        if (required <= Capacity && (yLows.IsEmpty || LowValuesBuffer is not null))
        {
            bool sorted = IsSortedByX;
            WriteSpans(context, PointsBuffer, xs, ys, xOrigin, MapMode.WriteNoOverwrite, RawAbsX, RawRelativeX, RawY, ref sorted, Count);
            if (!yLows.IsEmpty && LowValuesBuffer is not null && RawYLow is not null)
                WriteLowSpan(context, LowValuesBuffer, yLows, MapMode.WriteNoOverwrite, RawYLow, Count);
            Count = required;
            IsSortedByX = sorted;
            return;
        }

        int newCap = ComputeCapacity(required);
        CreateStructuredBuffer(device, newCap, PointStrideBytes, out var nextBuf, out var nextSrv);

        var nextAbsX = new double[newCap];
        var nextRelX = new float[newCap];
        var nextY = new float[newCap];
        Array.Copy(RawAbsX, nextAbsX, Count);
        Array.Copy(RawRelativeX, nextRelX, Count);
        Array.Copy(RawY, nextY, Count);

        bool nextSorted = IsSortedByX;
        var mapped = context.Map(nextBuf, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            float* dst = (float*)mapped.DataPointer;
            for (int i = 0; i < Count; i++)
            {
                *dst++ = nextRelX[i];
                *dst++ = nextY[i];
            }

            float prevX = Count > 0 ? nextRelX[Count - 1] : float.NegativeInfinity;
            for (int i = 0; i < xs.Length; i++)
            {
                float rx = (float)(xs[i] - xOrigin);
                if (rx < prevX) nextSorted = false;
                prevX = rx;
                int idx = Count + i;
                nextAbsX[idx] = xs[i];
                nextRelX[idx] = rx;
                nextY[idx] = ys[i];
                *dst++ = rx;
                *dst++ = ys[i];
            }
        }
        context.Unmap(nextBuf, 0);

        PointsSrv.Dispose();
        PointsBuffer.Dispose();
        PointsBuffer = nextBuf;
        PointsSrv = nextSrv;
        RawAbsX = nextAbsX;
        RawRelativeX = nextRelX;
        RawY = nextY;

        if (!yLows.IsEmpty || RawYLow is not null)
        {
            CreateStructuredBuffer(device, newCap, sizeof(float), out var nextLowBuf, out var nextLowSrv);
            var nextLow = new float[newCap];
            if (RawYLow is not null)
                Array.Copy(RawYLow, nextLow, Count);
            else
                Array.Copy(nextY, nextLow, Count);

            if (!yLows.IsEmpty)
                yLows.CopyTo(nextLow.AsSpan(Count));
            else
                ys.CopyTo(nextLow.AsSpan(Count));

            WriteLowSpan(context, nextLowBuf, nextLow.AsSpan(0, required), MapMode.WriteDiscard, nextLow, 0);
            LowValuesSrv?.Dispose();
            LowValuesBuffer?.Dispose();
            LowValuesBuffer = nextLowBuf;
            LowValuesSrv = nextLowSrv;
            RawYLow = nextLow;
        }

        Capacity = newCap;
        Count = required;
        IsSortedByX = nextSorted;
    }

    /// <summary>
    /// Selects the exact raw visible vertex index window via O(log N) binary search when sorted by X.
    /// Zero aggregation or decimation is performed.
    /// </summary>
    public void SelectVisibleRange(float viewMinX, float viewMaxX, out int startVertex, out int vertexCount)
    {
        if (Count <= 0)
        {
            startVertex = 0;
            vertexCount = 0;
            return;
        }

        if (!IsSortedByX || Count <= 2)
        {
            startVertex = 0;
            vertexCount = Count;
            return;
        }

        ScreenPixelMath.FindVisibleIndexWindow(RawRelativeX, Count, viewMinX, viewMaxX, out int start, out int end);
        startVertex = start;
        vertexCount = Math.Max(0, end - start + 1);
    }

    public bool TryGetVisibleYBounds(float viewMinX, float viewMaxX, out float minY, out float maxY)
    {
        minY = float.MaxValue;
        maxY = float.MinValue;
        if (Count <= 0)
            return false;

        SelectVisibleRange(viewMinX, viewMaxX, out int start, out int count);
        if (count <= 0)
            return false;

        int end = start + count;
        for (int i = start; i < end; i++)
        {
            float y = RawY[i];
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
            if (RawYLow is not null)
            {
                float yl = RawYLow[i];
                if (yl < minY) minY = yl;
                if (yl > maxY) maxY = yl;
            }
        }
        return minY <= maxY;
    }

    private static void CreateStructuredBuffer(
        ID3D11Device device,
        int elementCount,
        int strideBytes,
        out ID3D11Buffer buffer,
        out ID3D11ShaderResourceView srv)
    {
        var desc = new BufferDescription
        {
            ByteWidth = checked((uint)(elementCount * strideBytes)),
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.BufferStructured,
            StructureByteStride = (uint)strideBytes
        };

        buffer = device.CreateBuffer(desc);
        var srvDesc = new ShaderResourceViewDescription
        {
            Format = Format.Unknown,
            ViewDimension = ShaderResourceViewDimension.Buffer,
            Buffer = new BufferShaderResourceView
            {
                FirstElement = 0,
                NumElements = (uint)elementCount
            }
        };
        srv = device.CreateShaderResourceView(buffer, srvDesc);
    }

    private static void WriteItems(
        ID3D11DeviceContext context,
        ID3D11Buffer buffer,
        IReadOnlyList<ChartItem> items,
        double xOrigin,
        MapMode mapMode,
        double[] absXOut,
        float[] relXOut,
        float[] rawYOut,
        ref bool isSorted,
        int startIndex)
    {
        if (items.Count == 0)
            return;

        var mapped = context.Map(buffer, 0, mapMode, Vortice.Direct3D11.MapFlags.None);
        float prevX = startIndex > 0 ? relXOut[startIndex - 1] : float.NegativeInfinity;
        unsafe
        {
            float* dst = (float*)mapped.DataPointer + startIndex * 2;
            for (int i = 0; i < items.Count; i++)
            {
                ChartItem item = items[i];
                float rx = (float)(item.XValue - xOrigin);
                if (rx < prevX) isSorted = false;
                prevX = rx;

                int idx = startIndex + i;
                absXOut[idx] = item.XValue;
                relXOut[idx] = rx;
                rawYOut[idx] = item.YValue;

                *dst++ = rx;
                *dst++ = item.YValue;
            }
        }
        context.Unmap(buffer, 0);
    }

    private static void WriteSpans(
        ID3D11DeviceContext context,
        ID3D11Buffer buffer,
        ReadOnlySpan<double> xs,
        ReadOnlySpan<float> ys,
        double xOrigin,
        MapMode mapMode,
        double[] absXOut,
        float[] relXOut,
        float[] rawYOut,
        ref bool isSorted,
        int startIndex)
    {
        if (xs.Length == 0)
            return;

        var mapped = context.Map(buffer, 0, mapMode, Vortice.Direct3D11.MapFlags.None);
        float prevX = startIndex > 0 ? relXOut[startIndex - 1] : float.NegativeInfinity;
        unsafe
        {
            float* dst = (float*)mapped.DataPointer + startIndex * 2;
            for (int i = 0; i < xs.Length; i++)
            {
                double x = xs[i];
                float y = ys[i];
                float rx = (float)(x - xOrigin);
                if (rx < prevX) isSorted = false;
                prevX = rx;

                int idx = startIndex + i;
                absXOut[idx] = x;
                relXOut[idx] = rx;
                rawYOut[idx] = y;

                *dst++ = rx;
                *dst++ = y;
            }
        }
        context.Unmap(buffer, 0);
    }

    private static void WriteLowSpan(
        ID3D11DeviceContext context,
        ID3D11Buffer buffer,
        ReadOnlySpan<float> lows,
        MapMode mapMode,
        float[] lowOut,
        int startIndex)
    {
        if (lows.Length == 0)
            return;

        var mapped = context.Map(buffer, 0, mapMode, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            float* dst = (float*)mapped.DataPointer + startIndex;
            for (int i = 0; i < lows.Length; i++)
            {
                float v = lows[i];
                lowOut[startIndex + i] = v;
                *dst++ = v;
            }
        }
        context.Unmap(buffer, 0);
    }

    public void Dispose()
    {
        LowValuesSrv?.Dispose();
        LowValuesBuffer?.Dispose();
        PointsSrv.Dispose();
        PointsBuffer.Dispose();
    }
}

