namespace DataGathering.WPF.Models;

public sealed class ChartCommandRouter
{
    public event Action? ZoomInRequested;
    public event Action? ZoomOutRequested;
    public event Action? ResetViewRequested;

    public void RequestZoomIn() => ZoomInRequested?.Invoke();
    public void RequestZoomOut() => ZoomOutRequested?.Invoke();
    public void RequestResetView() => ResetViewRequested?.Invoke();
}

