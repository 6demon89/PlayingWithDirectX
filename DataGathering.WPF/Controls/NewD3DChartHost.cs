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
        {
            host._sceneDirty = true;
            host._overlayDirty = true;
        }
    }

    public NewD3DChartHost()
    {
        WindowReady += AttachSharedMemory;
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

    protected override void DrawChartLines(Vector2 min, Vector2 max)
    {
        if (_context is null || _constBuffer is null)
            return;

        bool useThickGeometry = LineThickness > 1.05f && _lineGeometryShader is not null;
        if (!useThickGeometry)
        {
            _context.GSSetShader(null);
            base.DrawChartLines(min, max);
            return;
        }

        GetViewBounds(min, max, out var viewMin, out var viewMax);
        Rect plot = GetPlotRect();
        var lineColors = RenderResource.Instance.LineColors;

        for (int colorIndex = 0; colorIndex < _seriesDrawOrder.Count; colorIndex++)
        {
            string senderId = _seriesDrawOrder[colorIndex];
            if (IsSeriesHidden(senderId))
                continue;

            if (!_seriesGpuData.TryGetValue(senderId, out var series) || series.RawCount < 2)
                continue;

            series.SelectDrawRange(viewMin.X, viewMax.X, plot.Width, out var buffer, out int startVertex, out int count);
            if (count < 2)
                continue;

            var color = lineColors[colorIndex % lineColors.Length];
            UpdateConstants(min, max, color);
            _singleVertexBuffer[0] = buffer;
            _context.IASetInputLayout(_inputLayout);
            _context.IASetVertexBuffers(0, _singleVertexBuffer, _singleStride, _singleOffset);
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
            _context.VSSetShader(_vertexShader);
            _context.GSSetShader(_lineGeometryShader);
            _context.PSSetShader(_pixelShader);
            _context.VSSetConstantBuffers(0, _singleConstBuffer);
            _context.GSSetConstantBuffers(0, _singleConstBuffer);
            _context.PSSetConstantBuffers(0, _singleConstBuffer);
            _context.Draw((uint)count, (uint)startVertex);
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
