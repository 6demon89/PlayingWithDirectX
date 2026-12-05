// ============================================================================
// File: DataGridAutoScrollBehavior.cs
// What it is: A WPF Attached Behavior for DataGrid controls that automatically
//             scrolls to the latest row when new items arrive, pausing whenever
//             the user hovers the mouse over the table or pauses capture.
// Analogy: Like an auto-scrolling live chat window that waits politely whenever
//          you rest your cursor over older messages to read them, and batches
//          rapid message bursts so the screen stays buttery smooth.
// Who uses it: EnOceanLiveFeedView.xaml attaches it directly to TelegramsGrid.
// Performance notes:
//   - Caches the internal ScrollViewer once per visual tree load (zero per-row walks).
//   - Coalesces burst CollectionChanged events with DispatcherPriority.Background
//     so scrolling executes once after WPF finishes virtualizing new containers.
// ============================================================================

using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace DataGathering.WPF.Behaviors;

/// <summary>
/// Attached behavior enabling deferred, coalesced, mouse-aware auto-scrolling on a <see cref="DataGrid"/>.
/// </summary>
/// <remarks>
/// Subscribes to <see cref="INotifyCollectionChanged.CollectionChanged"/> only while the
/// <see cref="DataGrid"/> is loaded and detaches cleanly on <c>Unloaded</c> to prevent leaks.
/// </remarks>
public static class DataGridAutoScrollBehavior
{
    /// <summary>Internal flag ensuring <c>Loaded</c> and <c>Unloaded</c> are hooked once per grid.</summary>
    private static readonly DependencyProperty IsHookedProperty =
        DependencyProperty.RegisterAttached(
            "IsHooked",
            typeof(bool),
            typeof(DataGridAutoScrollBehavior),
            new PropertyMetadata(false));

    /// <summary>Internal slot remembering the collection instance currently subscribed for change events.</summary>
    private static readonly DependencyProperty SubscribedCollectionProperty =
        DependencyProperty.RegisterAttached(
            "SubscribedCollection",
            typeof(INotifyCollectionChanged),
            typeof(DataGridAutoScrollBehavior),
            new PropertyMetadata(null));

    /// <summary>Internal slot storing the exact delegate instance for clean <c>-=</c> unsubscription.</summary>
    private static readonly DependencyProperty CollectionHandlerProperty =
        DependencyProperty.RegisterAttached(
            "CollectionHandler",
            typeof(NotifyCollectionChangedEventHandler),
            typeof(DataGridAutoScrollBehavior),
            new PropertyMetadata(null));

    /// <summary>Internal cache of the DataGrid's inner <see cref="ScrollViewer"/> to avoid repeated visual tree walks.</summary>
    private static readonly DependencyProperty CachedScrollViewerProperty =
        DependencyProperty.RegisterAttached(
            "CachedScrollViewer",
            typeof(ScrollViewer),
            typeof(DataGridAutoScrollBehavior),
            new PropertyMetadata(null));

    /// <summary>Internal count of the last row index scrolled to, skipping duplicate scroll calls.</summary>
    private static readonly DependencyProperty LastAutoScrollCountProperty =
        DependencyProperty.RegisterAttached(
            "LastAutoScrollCount",
            typeof(int),
            typeof(DataGridAutoScrollBehavior),
            new PropertyMetadata(0));

    /// <summary>Internal coalescing flag preventing multiple queued background scroll callbacks.</summary>
    private static readonly DependencyProperty IsAutoScrollPendingProperty =
        DependencyProperty.RegisterAttached(
            "IsAutoScrollPending",
            typeof(bool),
            typeof(DataGridAutoScrollBehavior),
            new PropertyMetadata(false));

    /// <summary>
    /// Attached property bound to the <see cref="INotifyCollectionChanged"/> source backing the grid.
    /// </summary>
    public static readonly DependencyProperty ObservedCollectionProperty =
        DependencyProperty.RegisterAttached(
            "ObservedCollection",
            typeof(INotifyCollectionChanged),
            typeof(DataGridAutoScrollBehavior),
            new PropertyMetadata(null, OnObservedCollectionChanged));

    /// <summary>Gets the observed collection attached to <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DataGrid"/>.</param>
    /// <returns>The observed <see cref="INotifyCollectionChanged"/> collection, or <c>null</c>.</returns>
    public static INotifyCollectionChanged? GetObservedCollection(DependencyObject obj) =>
        (INotifyCollectionChanged?)obj.GetValue(ObservedCollectionProperty);

    /// <summary>Sets the observed collection attached to <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DataGrid"/>.</param>
    /// <param name="value">Observable collection to watch for row additions.</param>
    public static void SetObservedCollection(DependencyObject obj, INotifyCollectionChanged? value) =>
        obj.SetValue(ObservedCollectionProperty, value);

    /// <summary>Attached flag enabling or disabling auto-scroll behavior (bound to ViewModel toggle).</summary>
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(DataGridAutoScrollBehavior),
            new PropertyMetadata(false));

    /// <summary>Gets whether auto-scroll is enabled on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DataGrid"/>.</param>
    /// <returns><c>true</c> if enabled; otherwise <c>false</c>.</returns>
    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);

    /// <summary>Sets whether auto-scroll is enabled on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DataGrid"/>.</param>
    /// <param name="value"><c>true</c> to enable auto-scrolling.</param>
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    /// <summary>Attached flag suppressing auto-scroll while live capture is paused.</summary>
    public static readonly DependencyProperty IsPausedProperty =
        DependencyProperty.RegisterAttached(
            "IsPaused",
            typeof(bool),
            typeof(DataGridAutoScrollBehavior),
            new PropertyMetadata(false));

    /// <summary>Gets whether capture pause suppresses auto-scroll on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DataGrid"/>.</param>
    /// <returns><c>true</c> if paused; otherwise <c>false</c>.</returns>
    public static bool GetIsPaused(DependencyObject obj) => (bool)obj.GetValue(IsPausedProperty);

    /// <summary>Sets whether capture pause suppresses auto-scroll on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DataGrid"/>.</param>
    /// <param name="value"><c>true</c> when paused.</param>
    public static void SetIsPaused(DependencyObject obj, bool value) => obj.SetValue(IsPausedProperty, value);

    /// <summary>Attached flag pausing auto-scroll automatically while the mouse pointer is over the grid.</summary>
    public static readonly DependencyProperty PauseOnMouseOverProperty =
        DependencyProperty.RegisterAttached(
            "PauseOnMouseOver",
            typeof(bool),
            typeof(DataGridAutoScrollBehavior),
            new PropertyMetadata(true));

    /// <summary>Gets whether mouse hover pauses auto-scroll on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DataGrid"/>.</param>
    /// <returns><c>true</c> to pause on hover; otherwise <c>false</c>.</returns>
    public static bool GetPauseOnMouseOver(DependencyObject obj) => (bool)obj.GetValue(PauseOnMouseOverProperty);

    /// <summary>Sets whether mouse hover pauses auto-scroll on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DataGrid"/>.</param>
    /// <param name="value"><c>true</c> to pause on hover.</param>
    public static void SetPauseOnMouseOver(DependencyObject obj, bool value) => obj.SetValue(PauseOnMouseOverProperty, value);

    /// <summary>Re-subscribes collection notifications when <see cref="ObservedCollectionProperty"/> changes.</summary>
    /// <param name="d">Target <see cref="DataGrid"/>.</param>
    /// <param name="e">Property change event data.</param>
    private static void OnObservedCollectionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
            return;

        EnsureLifecycleHooks(grid);
        UnsubscribeCollection(grid);

        if (grid.IsLoaded)
            SubscribeCollection(grid);
    }

    /// <summary>Hooks <c>Loaded</c> and <c>Unloaded</c> once per <see cref="DataGrid"/>.</summary>
    /// <param name="grid">Target <see cref="DataGrid"/>.</param>
    private static void EnsureLifecycleHooks(DataGrid grid)
    {
        if ((bool)grid.GetValue(IsHookedProperty))
            return;

        grid.SetValue(IsHookedProperty, true);
        grid.Loaded += OnGridLoaded;
        grid.Unloaded += OnGridUnloaded;
    }

    /// <summary>Subscribes to the observed collection when the <see cref="DataGrid"/> enters the visual tree.</summary>
    /// <param name="sender">The loaded <see cref="DataGrid"/>.</param>
    /// <param name="e">Routed event data.</param>
    private static void OnGridLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is DataGrid grid)
            SubscribeCollection(grid);
    }

    /// <summary>Detaches collection events and clears cached visual references when unloaded.</summary>
    /// <param name="sender">The unloaded <see cref="DataGrid"/>.</param>
    /// <param name="e">Routed event data.</param>
    private static void OnGridUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGrid grid)
            return;

        grid.SetValue(CachedScrollViewerProperty, null);
        grid.SetValue(IsAutoScrollPendingProperty, false);
        UnsubscribeCollection(grid);
    }

    /// <summary>Attaches a <c>CollectionChanged</c> listener to the grid's bound collection.</summary>
    /// <param name="grid">Target <see cref="DataGrid"/>.</param>
    private static void SubscribeCollection(DataGrid grid)
    {
        INotifyCollectionChanged? next = GetObservedCollection(grid);
        INotifyCollectionChanged? current = (INotifyCollectionChanged?)grid.GetValue(SubscribedCollectionProperty);
        if (ReferenceEquals(current, next))
            return;

        UnsubscribeCollection(grid);
        if (next is null)
            return;

        NotifyCollectionChangedEventHandler handler = (_, _) => HandleCollectionChanged(grid);
        grid.SetValue(SubscribedCollectionProperty, next);
        grid.SetValue(CollectionHandlerProperty, handler);
        next.CollectionChanged += handler;
    }

    /// <summary>Detaches any active <c>CollectionChanged</c> listener cleanly.</summary>
    /// <param name="grid">Target <see cref="DataGrid"/>.</param>
    private static void UnsubscribeCollection(DataGrid grid)
    {
        grid.SetValue(IsAutoScrollPendingProperty, false);
        if (grid.GetValue(SubscribedCollectionProperty) is INotifyCollectionChanged subscribed &&
            grid.GetValue(CollectionHandlerProperty) is NotifyCollectionChangedEventHandler handler)
        {
            subscribed.CollectionChanged -= handler;
        }

        grid.SetValue(SubscribedCollectionProperty, null);
        grid.SetValue(CollectionHandlerProperty, null);
    }

    /// <summary>
    /// Coalesces incoming collection updates and schedules a single <see cref="DispatcherPriority.Background"/> scroll.
    /// </summary>
    /// <param name="grid">Target <see cref="DataGrid"/>.</param>
    private static void HandleCollectionChanged(DataGrid grid)
    {
        int count = (GetObservedCollection(grid) as ICollection)?.Count ?? grid.Items.Count;
        if (count == 0)
        {
            grid.SetValue(LastAutoScrollCountProperty, 0);
            return;
        }

        if (!GetIsEnabled(grid) || GetIsPaused(grid))
            return;

        if (!grid.IsLoaded || !grid.IsVisible || (GetPauseOnMouseOver(grid) && grid.IsMouseOver))
            return;

        int lastCount = (int)grid.GetValue(LastAutoScrollCountProperty);
        if (count == lastCount || (bool)grid.GetValue(IsAutoScrollPendingProperty))
            return;

        // Defer until WPF's ListCollectionView and ItemContainerGenerator finish updating row containers.
        grid.SetValue(IsAutoScrollPendingProperty, true);
        grid.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ExecuteDeferredAutoScroll(grid)));
    }

    /// <summary>
    /// Performs the queued scroll using a cached <see cref="ScrollViewer"/> once layout catches up.
    /// </summary>
    /// <param name="grid">Target <see cref="DataGrid"/>.</param>
    private static void ExecuteDeferredAutoScroll(DataGrid grid)
    {
        grid.SetValue(IsAutoScrollPendingProperty, false);

        if (!grid.IsLoaded ||
            !grid.IsVisible ||
            !GetIsEnabled(grid) ||
            GetIsPaused(grid) ||
            (GetPauseOnMouseOver(grid) && grid.IsMouseOver))
        {
            return;
        }

        int itemsCount = grid.Items.Count;
        if (itemsCount == 0)
        {
            grid.SetValue(LastAutoScrollCountProperty, 0);
            return;
        }

        if (GetObservedCollection(grid) is ICollection observed && itemsCount != observed.Count)
            return;

        grid.SetValue(LastAutoScrollCountProperty, itemsCount);

        ScrollViewer? scrollViewer = (ScrollViewer?)grid.GetValue(CachedScrollViewerProperty);
        if (scrollViewer is null)
        {
            scrollViewer = FindVisualChild<ScrollViewer>(grid);
            if (scrollViewer is not null)
                grid.SetValue(CachedScrollViewerProperty, scrollViewer);
        }

        if (scrollViewer is not null)
            scrollViewer.ScrollToBottom();
        else
            grid.ScrollIntoView(grid.Items[itemsCount - 1]);
    }

    /// <summary>
    /// Walks WPF's visual tree under <paramref name="parent"/> to locate the first child of type <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">Target descendant <see cref="DependencyObject"/> type.</typeparam>
    /// <param name="parent">Starting visual tree node.</param>
    /// <returns>The first matching descendant, or <c>null</c> if none exists.</returns>
    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
                return typed;

            T? descendant = FindVisualChild<T>(child);
            if (descendant is not null)
                return descendant;
        }

        return null;
    }
}

