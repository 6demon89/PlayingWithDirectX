using System.Numerics;
using System.Windows;

namespace DataGathering.Charts.MathUtils;

public sealed class ScreenPixelMath
{
    public Point DataToPixel(double relX, float y, Vector2 viewMin, Vector2 viewMax, Rect plotRect)
    {
        double spanX = Math.Max(1e-9, viewMax.X - viewMin.X);
        double spanY = Math.Max(1e-9, viewMax.Y - viewMin.Y);
        double px = ((relX - viewMin.X) / spanX) * plotRect.Width + plotRect.Left;
        double py = plotRect.Bottom - ((y - viewMin.Y) / spanY) * plotRect.Height;
        return new Point(px, py);
    }

    public (double RelX, float Y) PixelToData(Point pixel, Vector2 viewMin, Vector2 viewMax, Rect plotRect)
    {
        double spanX = Math.Max(1e-9, viewMax.X - viewMin.X);
        double spanY = Math.Max(1e-9, viewMax.Y - viewMin.Y);
        double fx = plotRect.Width > 0 ? (pixel.X - plotRect.Left) / plotRect.Width : 0d;
        double fy = plotRect.Height > 0 ? (pixel.Y - plotRect.Top) / plotRect.Height : 0d;
        double relX = viewMin.X + fx * spanX;
        float y = (float)(viewMax.Y - fy * spanY);
        return (relX, y);
    }

    public static void FindVisibleIndexWindow(
        float[] sortedX,
        int count,
        float viewMinX,
        float viewMaxX,
        out int startIndex,
        out int endIndex)
    {
        if (count <= 0)
        {
            startIndex = 0;
            endIndex = -1;
            return;
        }

        int lo = 0;
        int hi = count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sortedX[mid] < viewMinX)
                lo = mid + 1;
            else
                hi = mid;
        }
        startIndex = Math.Max(0, lo - 1);

        lo = startIndex;
        hi = count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sortedX[mid] <= viewMaxX)
                lo = mid + 1;
            else
                hi = mid;
        }
        endIndex = Math.Min(count - 1, lo);
        if (endIndex < startIndex)
            endIndex = startIndex;
    }

    public static int FindNearestIndexSorted(float[] sortedX, int count, float targetX)
    {
        if (count <= 0)
            return -1;

        int lo = 0;
        int hi = count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sortedX[mid] < targetX)
                lo = mid + 1;
            else
                hi = mid;
        }

        if (lo <= 0) return 0;
        if (lo >= count) return count - 1;

        float dLeft = MathF.Abs(targetX - sortedX[lo - 1]);
        float dRight = MathF.Abs(sortedX[lo] - targetX);
        return dLeft <= dRight ? lo - 1 : lo;
    }
}

public static class ChartSyncBus
{
    private static readonly object SyncLock = new();
    private static readonly Dictionary<string, List<WeakReference<IChartViewportSyncTarget>>> Groups =
        new(StringComparer.Ordinal);

    public static void Register(string group, IChartViewportSyncTarget target)
    {
        if (string.IsNullOrWhiteSpace(group))
            return;

        lock (SyncLock)
        {
            if (!Groups.TryGetValue(group, out var list))
            {
                list = new List<WeakReference<IChartViewportSyncTarget>>();
                Groups[group] = list;
            }

            list.RemoveAll(wr => !wr.TryGetTarget(out var existing) || ReferenceEquals(existing, target));
            list.Add(new WeakReference<IChartViewportSyncTarget>(target));
        }
    }

    public static void Unregister(string group, IChartViewportSyncTarget target)
    {
        if (string.IsNullOrWhiteSpace(group))
            return;

        lock (SyncLock)
        {
            if (!Groups.TryGetValue(group, out var list))
                return;

            list.RemoveAll(wr => !wr.TryGetTarget(out var existing) || ReferenceEquals(existing, target));
            if (list.Count == 0)
                Groups.Remove(group);
        }
    }

    public static void BroadcastXRange(string group, IChartViewportSyncTarget source, double absMinX, double absMaxX)
    {
        if (string.IsNullOrWhiteSpace(group))
            return;

        List<IChartViewportSyncTarget> targets = new();
        lock (SyncLock)
        {
            if (!Groups.TryGetValue(group, out var list))
                return;

            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (!list[i].TryGetTarget(out var target))
                {
                    list.RemoveAt(i);
                    continue;
                }

                if (!ReferenceEquals(target, source))
                    targets.Add(target);
            }
        }

        for (int i = 0; i < targets.Count; i++)
            targets[i].ApplySyncedXRange(absMinX, absMaxX);
    }
}

public interface IChartViewportSyncTarget
{
    void ApplySyncedXRange(double absMinX, double absMaxX);
}

