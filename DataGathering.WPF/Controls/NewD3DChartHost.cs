using DataGathering.WPF.Models;
using DataGathering.WPF.Resources;
using System.Numerics;
using System.Windows;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DataGathering.WPF.Control;

public sealed class NewD3DChartHost : D3DLineChartHost
{
    private ID3D11GeometryShader? _lineGeometryShader;
    private SharedChartDataReader? _sharedChartDataReader;
    private Vector2? _zoomCenter;
    private Point? _panStart;

    public static readonly DependencyProperty SharedMemoryNameProperty =
        DependencyProperty.Register(
            nameof(SharedMemoryName),
            typeof(string),
            typeof(NewD3DChartHost),
            new PropertyMetadata(null, OnSharedMemoryNameChanged));

    public string? SharedMemoryName
    {
        get => (string?)GetValue(SharedMemoryNameProperty);
        set => SetValue(SharedMemoryNameProperty, value);
    }

    public static readonly DependencyProperty LineThicknessProperty =
        DependencyProperty.Register(
            nameof(LineThickness),
            typeof(float),
            typeof(NewD3DChartHost),
            new PropertyMetadata(2f, OnLineThicknessChanged),
            value => value is float thickness && float.IsFinite(thickness) && thickness > 0f && thickness <= 64f);

    public float LineThickness
    {
        get => (float)GetValue(LineThicknessProperty);
        set => SetValue(LineThicknessProperty, value);
    }

    private static void OnLineThicknessChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is NewD3DChartHost host)
            host._needsRender = true;
    }

    public NewD3DChartHost()
    {
        WindowReady += AttachSharedMemory;
        MouseLeftButtonDownAt += (x, y) => _panStart = new Point(x, y);
        MouseLeftButtonUpAt += (x, y) => _panStart = null;
        MouseMove += PanChart;
    }

    private static void OnSharedMemoryNameChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is NewD3DChartHost host)
            host.AttachSharedMemory();
    }

    private void AttachSharedMemory()
    {
        _sharedChartDataReader?.Dispose();
        _sharedChartDataReader = null;

        if (!string.IsNullOrWhiteSpace(SharedMemoryName))
            _sharedChartDataReader = SharedChartDataReader.Open(SharedMemoryName);
    }

    protected override void CreatePipeline()
    {
        base.CreatePipeline();
        if (_device is null)
            return;

        byte[] vertexShaderBytes = CompileBytecode("NewLineVertex.hlsl", "main", "vs_5_0").ToArray();
        _vertexShader?.Dispose();
        _vertexShader = _device.CreateVertexShader(vertexShaderBytes);

        var elements = new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0)
        };
        _inputLayout?.Dispose();
        _inputLayout = _device.CreateInputLayout(elements, vertexShaderBytes);

        byte[] geometryShaderBytes = CompileBytecode("NewLineGeometry.hlsl", "main", "gs_5_0").ToArray();
        _lineGeometryShader = _device.CreateGeometryShader(geometryShaderBytes);
    }

    protected override float GetLineThickness() => LineThickness;

    protected override Vector2 GetZoomCenter(Vector2 dataMin, Vector2 dataMax)
    {
        if (_zoomCenter is not Vector2 center)
            return base.GetZoomCenter(dataMin, dataMax);

        Vector2 halfRange = (dataMax - dataMin) * (0.5f / ZoomFactor);
        return new Vector2(
            Math.Clamp(center.X, dataMin.X + halfRange.X, dataMax.X - halfRange.X),
            Math.Clamp(center.Y, dataMin.Y + halfRange.Y, dataMax.Y - halfRange.Y));
    }

    protected override void OnChartXOriginChanged(double oldOrigin, double newOrigin)
    {
        if (_zoomCenter is Vector2 center)
            _zoomCenter = new Vector2((float)(center.X + oldOrigin - newOrigin), center.Y);
    }

    private void PanChart(int x, int y)
    {
        if (_panStart is not Point previous)
            return;
        if (ZoomFactor <= 1f)
        {
            _panStart = new Point(x, y);
            return;
        }

        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
        Rect plot = GetPlotRect();
        float deltaX = (float)(x - previous.X);
        float deltaY = (float)(y - previous.Y);
        Vector2 center = GetZoomCenter(dataMin, dataMax);
        center.X -= deltaX * (viewMax.X - viewMin.X) / (float)plot.Width;
        center.Y -= deltaY * (viewMax.Y - viewMin.Y) / (float)plot.Height;

        Vector2 halfRange = (dataMax - dataMin) * (0.5f / ZoomFactor);
        _zoomCenter = new Vector2(
            Math.Clamp(center.X, dataMin.X + halfRange.X, dataMax.X - halfRange.X),
            Math.Clamp(center.Y, dataMin.Y + halfRange.Y, dataMax.Y - halfRange.Y));
        _panStart = new Point(x, y);
        _needsRender = true;
    }

    protected override void HandleMouseWheel(int delta, int x, int y)
    {
        if (delta == 0)
            return;

        GetDataBounds(out var dataMin, out var dataMax);
        Rect plot = GetPlotRect();
        float xFraction = Math.Clamp((float)((x - plot.Left) / plot.Width), 0f, 1f);
        float yFraction = Math.Clamp((float)((y - plot.Top) / plot.Height), 0f, 1f);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);

        float nextZoom = Math.Clamp(ZoomFactor * (delta > 0 ? 1.1f : 0.9f), 1f, 10f);
        if (nextZoom == 1f)
        {
            _zoomCenter = null;
        }
        else
        {
            float anchorX = viewMin.X + xFraction * (viewMax.X - viewMin.X);
            float anchorY = viewMax.Y - yFraction * (viewMax.Y - viewMin.Y);
            float nextWidth = (dataMax.X - dataMin.X) / nextZoom;
            float nextHeight = (dataMax.Y - dataMin.Y) / nextZoom;
            _zoomCenter = new Vector2(
                anchorX + (0.5f - xFraction) * nextWidth,
                anchorY + (yFraction - 0.5f) * nextHeight);
        }

        ZoomFactor = nextZoom;
        _needsRender = true;
    }

    protected override void DrawChartLines(Vector2 min, Vector2 max)
    {
        if (_context is null || _constBuffer is null || _lineGeometryShader is null)
            return;

        int colorIndex = 0;
        var lineColors = RenderResource.Instance.LineColors;
        foreach (var (_, (buffer, count)) in _groupedVertexBuffers)
        {
            if (count == 0)
                continue;

            var color = lineColors[colorIndex % lineColors.Length];
            colorIndex++;
            if (count < 2)
                continue;

            UpdateConstants(min, max, color);
            _singleVertexBuffer[0] = buffer;
            _context.IASetVertexBuffers(0, _singleVertexBuffer, _singleStride, _singleOffset);
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
            _context.VSSetShader(_vertexShader);
            _context.GSSetShader(_lineGeometryShader);
            _context.PSSetShader(_pixelShader);
            _context.VSSetConstantBuffers(0, _singleConstBuffer);
            _context.GSSetConstantBuffers(0, _singleConstBuffer);
            _context.PSSetConstantBuffers(0, _singleConstBuffer);
            _context.Draw((uint)count, 0);
        }

        _context.GSSetShader(null);
    }

    protected override void RenderFrame()
    {
        if (_sharedChartDataReader?.TryReadSnapshot(out var items) == true)
        {
            if (ChartItemCollection is null)
            {
                var batch = new BatchObservableCollection<ChartItem>();
                batch.ReplaceAll(items);
                ChartItemCollection = batch;
            }
            else if (ChartItemCollection is BatchObservableCollection<ChartItem> batch)
            {
                batch.ReplaceAll(items);
            }
            else
            {
                ChartItemCollection.Clear();
                foreach (var item in items)
                    ChartItemCollection.Add(item);
            }
        }

        base.RenderFrame();
    }

    protected override void Cleanup()
    {
        _context?.ClearState();
        _lineGeometryShader?.Dispose();
        _lineGeometryShader = null;
        base.Cleanup();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sharedChartDataReader?.Dispose();
            _sharedChartDataReader = null;
        }
        base.Dispose(disposing);
    }
}
