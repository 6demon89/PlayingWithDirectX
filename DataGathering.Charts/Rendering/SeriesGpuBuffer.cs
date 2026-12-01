// ============================================================================
// File: SeriesGpuBuffer.cs
// Role: Manages a single chart series' GPU memory (Direct3D 11 StructuredBuffer
//       and ShaderResourceView) along with matching CPU arrays for ultra-fast
//       O(log N) visible-range culling, auto-fit Y bounds, and mouse hit-testing.
// Connections: Reads from ChartSeries or ChartItem lists, calls ScreenPixelMath
//       for binary-search culling, and binds PointsSrv / LowValuesSrv to the
//       HLSL shaders (t0 / t1).
// ============================================================================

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
/// Implements <see cref="IDisposable"/> to free native Direct3D GPU buffers when a series is removed or closed.
/// </summary>
public sealed class SeriesGpuBuffer : IDisposable
{
    /// <summary>Size in bytes of one GPU <c>float2</c> point (2 floats x 4 bytes = 8 bytes).</summary>
    public const int PointStrideBytes = sizeof(float) * 2;

    /// <summary>Direct3D 11 GPU buffer storing raw <c>float2(relX, y)</c> coordinates.</summary>
    public ID3D11Buffer PointsBuffer { get; private set; }
    /// <summary>Shader Resource View (SRV) bound to HLSL register <c>t0</c> so shaders can read <see cref="PointsBuffer"/>.</summary>
    public ID3D11ShaderResourceView PointsSrv { get; private set; }

    /// <summary>Optional GPU buffer storing lower Y values (<c>float</c>) for RangeBand series (<c>null</c> for normal series).</summary>
    public ID3D11Buffer? LowValuesBuffer { get; private set; }
    /// <summary>Optional SRV bound to HLSL register <c>t1</c> (<c>LowValues</c> in <c>Area.hlsl</c>).</summary>
    public ID3D11ShaderResourceView? LowValuesSrv { get; private set; }

    /// <summary>Gets the number of active points currently uploaded into the GPU buffer.</summary>
    public int Count { get; private set; }
    /// <summary>Gets the maximum number of points the current GPU buffer can hold before reallocating.</summary>
    public int Capacity { get; private set; }
    /// <summary>Gets whether every point appended so far has X &gt;= the previous point's X (enabling O(log N) binary-search culling).</summary>
    public bool IsSortedByX { get; private set; }

    /// <summary>CPU mirror of full-precision 64-bit X values (for exact tooltips and axis text).</summary>
    public double[] RawAbsX { get; private set; }
    /// <summary>CPU mirror of origin-shifted 32-bit float X values (matching GPU coordinates for fast binary search).</summary>
    public float[] RawRelativeX { get; private set; }
    /// <summary>CPU mirror of Y values (used for visible Y auto-fitting and hit-testing).</summary>
    public float[] RawY { get; private set; }
    /// <summary>Optional CPU mirror of lower Y bounds for RangeBand min/max calculation.</summary>
    public float[]? RawYLow { get; private set; }

    /// <summary>Gets or sets the <see cref="ChartSeries"/> linked to this GPU buffer when bound via a series object.</summary>
    public ChartSeries? BoundSeries { get; set; }

    /// <summary>
    /// Private constructor used by <see cref="CreateFromItems"/> and <see cref="CreateFromSeries"/>
    /// after GPU buffers and CPU mirror arrays have been allocated and populated.
    /// </summary>
    /// <param name="pointsBuffer">Allocated D3D11 structured buffer for <c>float2</c> points.</param>
    /// <param name="pointsSrv">Shader resource view for <paramref name="pointsBuffer"/>.</param>
    /// <param name="count">Active point count.</param>
    /// <param name="capacity">Allocated element capacity.</param>
    /// <param name="rawAbsX">CPU mirror of absolute 64-bit X values.</param>
    /// <param name="rawRelativeX">CPU mirror of origin-relative 32-bit X values.</param>
    /// <param name="rawY">CPU mirror of Y values.</param>
    /// <param name="isSortedByX">Whether X values are non-decreasing.</param>
    /// <param name="lowBuffer">Optional D3D11 buffer for lower Y values.</param>
    /// <param name="lowSrv">Optional SRV for <paramref name="lowBuffer"/>.</param>
    /// <param name="rawYLow">Optional CPU mirror of lower Y values.</param>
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

    /// <summary>
    /// Computes an over-allocated GPU buffer capacity (adding 50% headroom, minimum 256)
    /// so streaming appends do not reallocate the GPU buffer on every small batch.
    /// </summary>
    /// <param name="count">Required minimum element count.</param>
    /// <returns>The recommended element capacity to allocate.</returns>
    public static int ComputeCapacity(int count) =>
        Math.Max(256, count > int.MaxValue / 2 ? count : count + Math.Max(256, count / 2));

    /// <summary>
    /// Allocates GPU and CPU buffers and uploads an initial list of <see cref="ChartItem"/> samples.
    /// </summary>
    /// <param name="device">Direct3D 11 device used to create GPU resources.</param>
    /// <param name="context">Direct3D 11 immediate context used to map and upload data to the GPU.</param>
    /// <param name="items">Initial data points to upload.</param>
    /// <param name="xOrigin">Reference X origin subtracted from 64-bit X values so GPU 32-bit floats keep high precision.</param>
    /// <returns>A populated <see cref="SeriesGpuBuffer"/>.</returns>
    public static SeriesGpuBuffer CreateFromItems(
        ID3D11Device device,
        ID3D11DeviceContext context,
        IReadOnlyList<ChartItem> items,
        double xOrigin)
    {
        // Compute padded capacity and allocate the D3D11 structured buffer + SRV.
        int count = items.Count;
        int capacity = ComputeCapacity(count);
        CreateStructuredBuffer(device, capacity, PointStrideBytes, out var buffer, out var srv);

        // Allocate matching CPU Structure-of-Arrays mirrors.
        var absX = new double[capacity];
        var relX = new float[capacity];
        var rawY = new float[capacity];
        bool sorted = true;

        // Upload all items starting at index 0 using WriteDiscard (safe because the buffer is brand new).
        WriteItems(context, buffer, items, xOrigin, MapMode.WriteDiscard, absX, relX, rawY, ref sorted, 0);
        return new SeriesGpuBuffer(buffer, srv, count, capacity, absX, relX, rawY, sorted);
    }

    /// <summary>
    /// Allocates GPU and CPU buffers and uploads an initial <see cref="ChartSeries"/> (including optional <c>YLow</c> bounds).
    /// </summary>
    /// <param name="device">Direct3D 11 device used to allocate buffers.</param>
    /// <param name="context">Direct3D 11 device context used for uploading.</param>
    /// <param name="series">Source <see cref="ChartSeries"/> containing SoA spans.</param>
    /// <param name="xOrigin">Reference X origin subtracted before converting X to 32-bit GPU float.</param>
    /// <returns>A populated <see cref="SeriesGpuBuffer"/> bound to <paramref name="series"/>.</returns>
    public static SeriesGpuBuffer CreateFromSeries(
        ID3D11Device device,
        ID3D11DeviceContext context,
        ChartSeries series,
        double xOrigin)
    {
        // Allocate primary GPU StructuredBuffer<float2> and CPU mirrors.
        int count = series.Count;
        int capacity = ComputeCapacity(count);
        CreateStructuredBuffer(device, capacity, PointStrideBytes, out var buffer, out var srv);

        var absX = new double[capacity];
        var relX = new float[capacity];
        var rawY = new float[capacity];
        bool sorted = true;

        // Upload X and Y spans directly into GPU memory.
        WriteSpans(context, buffer, series.XSpan, series.YSpan, xOrigin, MapMode.WriteDiscard, absX, relX, rawY, ref sorted, 0);

        // If the series carries lower bounds (RangeBand), allocate and upload a parallel float StructuredBuffer.
        ID3D11Buffer? lowBuf = null;
        ID3D11ShaderResourceView? lowSrv = null;
        float[]? rawYLow = null;
        if (series.HasLowValues)
        {
            CreateStructuredBuffer(device, capacity, sizeof(float), out lowBuf, out lowSrv);
            rawYLow = new float[capacity];
            WriteLowSpan(context, lowBuf, series.YLowSpan, MapMode.WriteDiscard, rawYLow, 0);
        }

        // Return the constructed wrapper with BoundSeries initialized via object-initializer syntax.
        return new SeriesGpuBuffer(buffer, srv, count, capacity, absX, relX, rawY, sorted, lowBuf, lowSrv, rawYLow)
        {
            BoundSeries = series
        };
    }

    /// <summary>
    /// Appends new <see cref="ChartItem"/> points to the GPU buffer. Uses fast <see cref="MapMode.WriteNoOverwrite"/>
    /// when existing capacity suffices, or allocates a larger GPU buffer and copies existing points over.
    /// </summary>
    /// <param name="device">Direct3D 11 device (needed if the buffer must grow).</param>
    /// <param name="context">Direct3D 11 context for mapping GPU memory.</param>
    /// <param name="appended">Newly appended items to write after the current <see cref="Count"/>.</param>
    /// <param name="xOrigin">Reference X origin matching earlier points.</param>
    public void AppendItems(
        ID3D11Device device,
        ID3D11DeviceContext context,
        IReadOnlyList<ChartItem> appended,
        double xOrigin)
    {
        // Nothing to upload if the batch is empty.
        if (appended.Count == 0)
            return;

        int required = checked(Count + appended.Count);
        // Fast path: if the new points fit inside existing capacity, append directly without overwriting active GPU memory.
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

        // Allocate enlarged CPU mirror arrays and copy existing values into them.
        var nextAbsX = new double[newCap];
        var nextRelX = new float[newCap];
        var nextY = new float[newCap];
        Array.Copy(RawAbsX, nextAbsX, Count);
        Array.Copy(RawRelativeX, nextRelX, Count);
        Array.Copy(RawY, nextY, Count);

        bool nextSorted = IsSortedByX;
        // Map the brand-new GPU buffer so we can write both old and newly appended points sequentially via raw float* pointer.
        var mapped = context.Map(nextBuf, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        // unsafe allows raw C-style pointer arithmetic directly into Direct3D's mapped memory page for peak upload speed.
        unsafe
        {
            float* dst = (float*)mapped.DataPointer;
            // First copy existing points from the CPU mirrors into the new GPU buffer.
            for (int i = 0; i < Count; i++)
            {
                *dst++ = nextRelX[i];
                *dst++ = nextY[i];
            }

            // Then append the new items while tracking whether X remains monotonically sorted.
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
        // Unmap commits the CPU writes back to the GPU driver.
        context.Unmap(nextBuf, 0);

        // Dispose the old smaller GPU buffer and SRV, then swap in the new ones.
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

    /// <summary>
    /// Appends raw SoA spans (<paramref name="xs"/>, <paramref name="ys"/>, and optional <paramref name="yLows"/>)
    /// to the GPU buffer, growing both primary and low-value buffers if capacity is exceeded.
    /// </summary>
    /// <param name="device">Direct3D 11 device used when reallocating larger GPU buffers.</param>
    /// <param name="context">Direct3D 11 context for mapping and writing GPU memory.</param>
    /// <param name="xs">Span of X values to append.</param>
    /// <param name="ys">Span of Y values to append.</param>
    /// <param name="yLows">Optional span of lower Y bounds.</param>
    /// <param name="xOrigin">Reference X origin subtracted before float conversion.</param>
    public void AppendSpans(
        ID3D11Device device,
        ID3D11DeviceContext context,
        ReadOnlySpan<double> xs,
        ReadOnlySpan<float> ys,
        ReadOnlySpan<float> yLows,
        double xOrigin)
    {
        // Exit early if there are no points to append.
        if (xs.Length == 0)
            return;

        int required = checked(Count + xs.Length);
        // Fast path: fits inside existing capacity and doesn't newly introduce a missing LowValuesBuffer.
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

        // Slow/growth path: allocate larger GPU buffers and CPU mirror arrays.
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
            // Write previously stored points into the new GPU buffer.
            for (int i = 0; i < Count; i++)
            {
                *dst++ = nextRelX[i];
                *dst++ = nextY[i];
            }

            // Write newly appended span points and update sort tracking.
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

        // Release old primary GPU resources and commit the resized arrays.
        PointsSrv.Dispose();
        PointsBuffer.Dispose();
        PointsBuffer = nextBuf;
        PointsSrv = nextSrv;
        RawAbsX = nextAbsX;
        RawRelativeX = nextRelX;
        RawY = nextY;

        // If lower bounds exist (either previously or in this append), rebuild LowValuesBuffer to match newCap.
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

            // Upload the full low-value range and swap out the old low-value GPU resources.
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
    /// <param name="viewMinX">Left edge of the visible X range in relative float space.</param>
    /// <param name="viewMaxX">Right edge of the visible X range in relative float space.</param>
    /// <param name="startVertex">Outputs the first vertex index to draw.</param>
    /// <param name="vertexCount">Outputs how many consecutive vertices fall inside the visible window.</param>
    public void SelectVisibleRange(float viewMinX, float viewMaxX, out int startVertex, out int vertexCount)
    {
        // Guard clause: empty series draws nothing.
        if (Count <= 0)
        {
            startVertex = 0;
            vertexCount = 0;
            return;
        }

        // Unsorted data or tiny series (<= 2 points) cannot be binary-searched safely, so draw all points.
        if (!IsSortedByX || Count <= 2)
        {
            startVertex = 0;
            vertexCount = Count;
            return;
        }

        // Use binary search to find the inclusive [start, end] window (with 1-point margin outside edges).
        ScreenPixelMath.FindVisibleIndexWindow(RawRelativeX, Count, viewMinX, viewMaxX, out int start, out int end);
        startVertex = start;
        vertexCount = Math.Max(0, end - start + 1);
    }

    /// <summary>
    /// Scans only the points visible between <paramref name="viewMinX"/> and <paramref name="viewMaxX"/>
    /// to determine the minimum and maximum Y values (used for "Fit Y to Visible").
    /// </summary>
    /// <param name="viewMinX">Left edge of the visible X range in relative float space.</param>
    /// <param name="viewMaxX">Right edge of the visible X range in relative float space.</param>
    /// <param name="minY">Outputs the lowest Y (or YLow) value found in the visible window.</param>
    /// <param name="maxY">Outputs the highest Y value found in the visible window.</param>
    /// <returns><c>true</c> if at least one visible point existed and valid bounds were computed; otherwise <c>false</c>.</returns>
    public bool TryGetVisibleYBounds(float viewMinX, float viewMaxX, out float minY, out float maxY)
    {
        // Initialize extrema inverted so the first point overwrites both.
        minY = float.MaxValue;
        maxY = float.MinValue;
        if (Count <= 0)
            return false;

        // Restrict the scan to only the visible index range.
        SelectVisibleRange(viewMinX, viewMaxX, out int start, out int count);
        if (count <= 0)
            return false;

        // Linear scan over the visible window updating minY and maxY (checking RawYLow too when present).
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

    /// <summary>
    /// Allocates a dynamic CPU-writable Direct3D 11 StructuredBuffer and matching Shader Resource View (SRV).
    /// </summary>
    /// <param name="device">Direct3D 11 device.</param>
    /// <param name="elementCount">Number of elements the buffer can store.</param>
    /// <param name="strideBytes">Size of a single element in bytes (8 for <c>float2</c>, 4 for <c>float</c>).</param>
    /// <param name="buffer">Outputs the created GPU buffer.</param>
    /// <param name="srv">Outputs the created SRV for binding to HLSL shaders.</param>
    private static void CreateStructuredBuffer(
        ID3D11Device device,
        int elementCount,
        int strideBytes,
        out ID3D11Buffer buffer,
        out ID3D11ShaderResourceView srv)
    {
        // Configure a Dynamic, CPU-writable StructuredBuffer readable by vertex/pixel shaders.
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
        // Describe how HLSL sees the buffer elements (Format.Unknown is required for StructuredBuffers).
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

    /// <summary>
    /// Maps a GPU buffer and copies <see cref="ChartItem"/> coordinates into both the GPU buffer
    /// and the CPU mirror arrays starting at <paramref name="startIndex"/>.
    /// </summary>
    /// <param name="context">Direct3D 11 device context.</param>
    /// <param name="buffer">Target GPU structured buffer.</param>
    /// <param name="items">Items to copy.</param>
    /// <param name="xOrigin">Reference X origin subtracted from each XValue.</param>
    /// <param name="mapMode">D3D11 map mode (<c>WriteDiscard</c> for fresh buffers, <c>WriteNoOverwrite</c> for appending).</param>
    /// <param name="absXOut">Destination CPU array for 64-bit X values.</param>
    /// <param name="relXOut">Destination CPU array for 32-bit relative X values.</param>
    /// <param name="rawYOut">Destination CPU array for Y values.</param>
    /// <param name="isSorted">Updated to <c>false</c> if any X coordinate decreases relative to the prior point.</param>
    /// <param name="startIndex">Starting element index in both GPU and CPU arrays.</param>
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
        // Guard clause: skip mapping GPU memory if nothing needs writing.
        if (items.Count == 0)
            return;

        // Lock/map the GPU buffer into CPU-accessible address space.
        var mapped = context.Map(buffer, 0, mapMode, Vortice.Direct3D11.MapFlags.None);
        float prevX = startIndex > 0 ? relXOut[startIndex - 1] : float.NegativeInfinity;
        unsafe
        {
            // Advance pointer by startIndex * 2 floats (each point is a float2 = 2 floats).
            float* dst = (float*)mapped.DataPointer + startIndex * 2;
            for (int i = 0; i < items.Count; i++)
            {
                ChartItem item = items[i];
                // Shift by xOrigin before casting to float so zooming into large Unix timestamps stays smooth.
                float rx = (float)(item.XValue - xOrigin);
                if (rx < prevX) isSorted = false;
                prevX = rx;

                int idx = startIndex + i;
                absXOut[idx] = item.XValue;
                relXOut[idx] = rx;
                rawYOut[idx] = item.YValue;

                // Write float2(rx, YValue) directly into mapped GPU memory.
                *dst++ = rx;
                *dst++ = item.YValue;
            }
        }
        context.Unmap(buffer, 0);
    }

    /// <summary>
    /// Maps a GPU buffer and copies parallel SoA X/Y spans into GPU memory and CPU mirrors.
    /// </summary>
    /// <param name="context">Direct3D 11 device context.</param>
    /// <param name="buffer">Target GPU structured buffer.</param>
    /// <param name="xs">Source span of 64-bit X coordinates.</param>
    /// <param name="ys">Source span of 32-bit Y values.</param>
    /// <param name="xOrigin">Reference X origin subtracted before float conversion.</param>
    /// <param name="mapMode">D3D11 map mode (<c>WriteDiscard</c> or <c>WriteNoOverwrite</c>).</param>
    /// <param name="absXOut">Destination CPU array for 64-bit X values.</param>
    /// <param name="relXOut">Destination CPU array for 32-bit relative X values.</param>
    /// <param name="rawYOut">Destination CPU array for Y values.</param>
    /// <param name="isSorted">Updated to <c>false</c> if X values are not monotonically non-decreasing.</param>
    /// <param name="startIndex">Starting element index in both GPU and CPU arrays.</param>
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
            // Advance pointer to the starting float2 slot.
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

    /// <summary>
    /// Maps the optional <c>LowValues</c> GPU buffer and copies lower-bound Y floats for RangeBand rendering.
    /// </summary>
    /// <param name="context">Direct3D 11 device context.</param>
    /// <param name="buffer">Target GPU buffer of 32-bit floats.</param>
    /// <param name="lows">Source span of lower Y bounds.</param>
    /// <param name="mapMode">D3D11 map mode (<c>WriteDiscard</c> or <c>WriteNoOverwrite</c>).</param>
    /// <param name="lowOut">Destination CPU mirror array.</param>
    /// <param name="startIndex">Starting element index.</param>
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
            // Each element in LowValuesBuffer is 1 float wide.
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

    /// <summary>
    /// Releases all Direct3D 11 GPU buffers and shader resource views owned by this series.
    /// </summary>
    public void Dispose()
    {
        LowValuesSrv?.Dispose();
        LowValuesBuffer?.Dispose();
        PointsSrv.Dispose();
        PointsBuffer.Dispose();
    }
}

