namespace DataGathering.WPF.Services;

internal class ViewPortManager
{
    public float StartXView { get; private set; }
    public float EndXView { get; private set; }

    public float XMin { get; set; }
    public float XMax { get; set; }

    public void SetInitialView(float start, float duration)
    {
        StartXView = start;
        EndXView = start + duration;
    }

    public void SetViewport(float start, float end)
    {
        StartXView = Math.Max(XMin, start);
        EndXView = Math.Min(XMax, end);
    }

    public bool IsInView(float x)=> x >= StartXView && x <= EndXView;

    public float GetViewDuration() => EndXView - StartXView;

    public float GetViewCenter() => (StartXView + EndXView) / 2;

    public void Zoom(float zoomFactor)
    {
        if (zoomFactor <= 0) throw new ArgumentOutOfRangeException(nameof(zoomFactor), "Zoom factor must be greater than zero.");
        float center = GetViewCenter();
        float halfDuration = GetViewDuration() / 2 / zoomFactor;
        StartXView = Math.Max(XMin, center - halfDuration);
        EndXView = Math.Min(XMax, center + halfDuration);
        // Adjust if we are out of bounds after zooming
        if (StartXView == XMin)
        {
            EndXView = Math.Min(XMax, StartXView + 2 * halfDuration);
        }
        else if (EndXView == XMax)
        {
            StartXView = Math.Max(XMin, EndXView - 2 * halfDuration);
        }
    }

    public void Pan(float delta)
    {
        float newStart = StartXView + delta;
        float newEnd = EndXView + delta;
        if (newStart < XMin)
        {
            StartXView = XMin;
            EndXView = XMin + GetViewDuration();
        }
        else if (newEnd > XMax)
        {
            EndXView = XMax;
            StartXView = XMax - GetViewDuration();
        }
        else
        {
            StartXView = newStart;
            EndXView = newEnd;
        }
    }
}
