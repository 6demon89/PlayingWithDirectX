// ChartSyncBus.cs: Thread-safe publish/subscribe hub that keeps X-axis pan and zoom synchronized across
// multiple chart controls that share the same group name.
// Think of it like a walkie-talkie radio channel: when one chart pans or zooms, it broadcasts its new X range
// on that channel name, and every other chart tuned to the same channel jumps to match (while the sender ignores
// its own echo). Using `WeakReference<T>` means closed charts are automatically forgotten without memory leaks.
// Fits in DataGathering.Charts.MathUtils alongside `IChartViewportSyncTarget` and `ScreenPixelMath`.
// C# keywords used: `public`, `static class` (global shared helper with no instances), `private static readonly`,
// `lock` (thread safety), `WeakReference<T>` (non-owning reference), and `out` variable pattern.

namespace DataGathering.Charts.MathUtils;

/// <summary>
/// Thread-safe publish/subscribe bus that links X-axis pan and zoom across multiple charts
/// that share the same group name, using <see cref="WeakReference{T}"/> so closed charts are not leaked in memory.
/// </summary>
/// <remarks>
/// Because <c>ChartSyncBus</c> is a <c>static class</c>, it holds process-wide group registrations and cannot be instantiated.
/// Notifications are invoked outside the internal lock to prevent deadlocks if a target updates UI state.
/// </remarks>
public static class ChartSyncBus
{
    /// <summary>Lock object protecting concurrent reads/writes to <see cref="Groups"/> across threads.</summary>
    private static readonly object SyncLock = new();

    /// <summary>Maps each sync group name (case-sensitive ordinal comparison) to weak references of participating charts.</summary>
    private static readonly Dictionary<string, List<WeakReference<IChartViewportSyncTarget>>> Groups =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Subscribes a chart control to a named X-axis sync group.
    /// </summary>
    /// <param name="group">Non-empty group identifier shared by linked charts.</param>
    /// <param name="target">The chart control implementing <see cref="IChartViewportSyncTarget"/>.</param>
    public static void Register(string group, IChartViewportSyncTarget target)
    {
        // Ignore empty or whitespace-only group names.
        if (string.IsNullOrWhiteSpace(group))
            return;

        // Acquire exclusive lock before mutating the shared dictionary/list.
        lock (SyncLock)
        {
            // Create the subscriber list the first time this group name is used.
            if (!Groups.TryGetValue(group, out var list))
            {
                list = new List<WeakReference<IChartViewportSyncTarget>>();
                Groups[group] = list;
            }

            // Prune any garbage-collected charts and avoid duplicate entries for the same target.
            list.RemoveAll(wr => !wr.TryGetTarget(out var existing) || ReferenceEquals(existing, target));
            // Store a WeakReference so the garbage collector can still free the chart if it closes without calling Unregister.
            list.Add(new WeakReference<IChartViewportSyncTarget>(target));
        }
    }

    /// <summary>
    /// Removes a chart control from a named X-axis sync group.
    /// </summary>
    /// <param name="group">Group identifier the chart was registered under.</param>
    /// <param name="target">The chart control to remove.</param>
    public static void Unregister(string group, IChartViewportSyncTarget target)
    {
        // Ignore empty or whitespace-only group names.
        if (string.IsNullOrWhiteSpace(group))
            return;

        lock (SyncLock)
        {
            // Exit early if this group has no registered targets.
            if (!Groups.TryGetValue(group, out var list))
                return;

            // Remove dead weak references and the specified target.
            list.RemoveAll(wr => !wr.TryGetTarget(out var existing) || ReferenceEquals(existing, target));
            // Clean up the dictionary entry when the last subscriber leaves.
            if (list.Count == 0)
                Groups.Remove(group);
        }
    }

    /// <summary>
    /// Broadcasts a new visible X-axis range from <paramref name="source"/> to all other live charts in the same <paramref name="group"/>.
    /// </summary>
    /// <param name="group">Group identifier linking the charts.</param>
    /// <param name="source">The chart that initiated the pan/zoom (skipped so it does not re-apply to itself).</param>
    /// <param name="absMinX">New absolute minimum X value of the visible viewport.</param>
    /// <param name="absMaxX">New absolute maximum X value of the visible viewport.</param>
    public static void BroadcastXRange(string group, IChartViewportSyncTarget source, double absMinX, double absMaxX)
    {
        // Ignore empty or whitespace-only group names.
        if (string.IsNullOrWhiteSpace(group))
            return;

        // Snapshot live targets inside the lock, then notify them outside the lock to prevent deadlocks.
        List<IChartViewportSyncTarget> targets = new();
        lock (SyncLock)
        {
            if (!Groups.TryGetValue(group, out var list))
                return;

            // Iterate backward so dead WeakReferences can be safely removed via RemoveAt(i).
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (!list[i].TryGetTarget(out var target))
                {
                    list.RemoveAt(i);
                    continue;
                }

                // Skip the originating chart so we don't trigger an infinite feedback loop.
                if (!ReferenceEquals(target, source))
                    targets.Add(target);
            }
        }

        // Apply the synced X range to every other live chart in the group.
        for (int i = 0; i < targets.Count; i++)
            targets[i].ApplySyncedXRange(absMinX, absMaxX);
    }
}
