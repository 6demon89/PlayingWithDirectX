// Code-behind for EnOceanLiveFeedView.xaml, which shows the live EnOcean telegram table alongside a collapsible EEP inspector.
// Handles two UI behaviors that pure XAML bindings cannot express cleanly:
// 1. Deferred, mouse-aware auto-scrolling to the newest telegram row.
// 2. Saving/restoring the EEP inspector column width when toggled or dragged via GridSplitter.

using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the EnOcean live telegram feed <see cref="UserControl"/>.
/// Coordinates auto-scroll behavior for <c>TelegramsGrid</c> and column sizing for the collapsible <c>EepInspectorCol</c>.
/// The <c>partial</c> keyword joins this file with the XAML-generated class from EnOceanLiveFeedView.xaml.
/// </summary>
public partial class EnOceanLiveFeedView : UserControl
{
    /// <summary>
    /// View model currently subscribed for property and collection change events; nullable (<c>?</c>) when detached.
    /// </summary>
    private EnOceanWorkbenchViewModel? _subscribedViewModel;

    /// <summary>
    /// Remembers the user's preferred EEP inspector pane width in pixels across collapse/expand cycles.
    /// </summary>
    private double _savedInspectorWidth = 320;

    /// <summary>
    /// Tracks the last row count scrolled to, preventing duplicate scroll operations when no new rows arrived.
    /// </summary>
    private int _lastAutoScrollCount;

    /// <summary>
    /// Coalesces rapid collection updates so only one background scroll job is queued at a time.
    /// </summary>
    private bool _isAutoScrollPending;

    /// <summary>
    /// Cached reference to the internal <see cref="ScrollViewer"/> inside <c>TelegramsGrid</c> for fast scrolling.
    /// </summary>
    private ScrollViewer? _cachedScrollViewer;

    /// <summary>
    /// Initializes a new instance of <see cref="EnOceanLiveFeedView"/> and registers WPF lifecycle handlers.
    /// </summary>
    public EnOceanLiveFeedView()
    {
        // InitializeComponent() builds the DataGrid, GridSplitter, and column definitions declared in EnOceanLiveFeedView.xaml.
        InitializeComponent();

        // Hook lifecycle events to subscribe/unsubscribe cleanly and avoid memory leaks when switching views.
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>
    /// Handles the WPF <c>Loaded</c> event and attaches to the current <see cref="EnOceanWorkbenchViewModel"/>.
    /// </summary>
    /// <param name="sender">The control raising the event.</param>
    /// <param name="e">Routed event arguments supplied by WPF.</param>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(DataContext as EnOceanWorkbenchViewModel);
    }

    /// <summary>
    /// Handles changes to <see cref="FrameworkElement.DataContext"/> and rebinds event subscriptions.
    /// </summary>
    /// <param name="sender">The control whose DataContext changed.</param>
    /// <param name="e">Event data providing the new DataContext in <c>NewValue</c>.</param>
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachViewModel(e.NewValue as EnOceanWorkbenchViewModel);
    }

    /// <summary>
    /// Handles the WPF <c>Unloaded</c> event by clearing cached visual references and detaching view-model events.
    /// </summary>
    /// <param name="sender">The control raising the event.</param>
    /// <param name="e">Routed event arguments supplied by WPF.</param>
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _cachedScrollViewer = null;
        _isAutoScrollPending = false;
        DetachViewModel();
    }

    /// <summary>
    /// Called when the user finishes dragging the vertical <see cref="GridSplitter"/> next to the EEP inspector.
    /// Clamps and saves the chosen pixel width while keeping the telegram table flexible (<c>1*</c>).
    /// </summary>
    /// <param name="sender">The <c>GridSplitter</c> thumb that finished dragging.</param>
    /// <param name="e">Drag completion details.</param>
    private void OnEepInspectorSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_subscribedViewModel is null || !_subscribedViewModel.IsInspectorExpanded)
            return;

        // Restrict inspector width between 220px and 520px, then persist it for future expand/collapse toggles.
        double clamped = Math.Clamp(EepInspectorCol.ActualWidth, 220, 520);
        _savedInspectorWidth = clamped;
        EepInspectorCol.Width = new GridLength(clamped, GridUnitType.Pixel);
        TelegramsCol.Width = new GridLength(1, GridUnitType.Star);
    }

    /// <summary>
    /// Subscribes to <paramref name="vm"/> property and collection notifications after detaching any prior view model.
    /// </summary>
    /// <param name="vm">The new <see cref="EnOceanWorkbenchViewModel"/>, or <c>null</c> if none is present.</param>
    private void AttachViewModel(EnOceanWorkbenchViewModel? vm)
    {
        if (ReferenceEquals(_subscribedViewModel, vm))
            return;

        DetachViewModel();
        if (vm is null)
            return;

        _subscribedViewModel = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        vm.DisplayedTelegrams.CollectionChanged += OnTelegramsCollectionChanged;
        ApplyInspectorColumnState(vm.IsInspectorExpanded);
    }

    /// <summary>
    /// Unsubscribes from the currently attached view model so garbage collection is not blocked.
    /// </summary>
    private void DetachViewModel()
    {
        _isAutoScrollPending = false;
        if (_subscribedViewModel is null)
            return;

        _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribedViewModel.DisplayedTelegrams.CollectionChanged -= OnTelegramsCollectionChanged;
        _subscribedViewModel = null;
    }

    /// <summary>
    /// Responds to additions/resets in <c>DisplayedTelegrams</c> and schedules an auto-scroll to the bottom when appropriate.
    /// </summary>
    /// <param name="sender">The observable collection that changed (nullable).</param>
    /// <param name="e">Collection change details (add, remove, reset, etc.).</param>
    private void OnTelegramsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_subscribedViewModel is null)
            return;

        int count = _subscribedViewModel.DisplayedTelegrams.Count;
        if (count == 0)
        {
            _lastAutoScrollCount = 0;
            return;
        }

        // Skip auto-scroll when the user disabled it or paused live capture.
        if (!_subscribedViewModel.IsAutoScrollEnabled || _subscribedViewModel.IsCapturePaused)
            return;

        // Also pause auto-scroll if the user is hovering over the grid to read a specific row.
        if (!IsLoaded || !TelegramsGrid.IsVisible || TelegramsGrid.IsMouseOver)
            return;

        if (count == _lastAutoScrollCount || _isAutoScrollPending)
            return;

        // Defer until after WPF's ListCollectionView and ItemContainerGenerator finish processing the Reset
        _isAutoScrollPending = true;
        // DispatcherPriority.Background runs ExecuteDeferredAutoScroll on the UI thread after layout/binding catch up.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ExecuteDeferredAutoScroll));
    }

    /// <summary>
    /// Executes the queued auto-scroll once WPF finishes generating rows for the updated collection.
    /// </summary>
    private void ExecuteDeferredAutoScroll()
    {
        _isAutoScrollPending = false;

        if (_subscribedViewModel is null ||
            !IsLoaded ||
            !TelegramsGrid.IsVisible ||
            !_subscribedViewModel.IsAutoScrollEnabled ||
            _subscribedViewModel.IsCapturePaused ||
            TelegramsGrid.IsMouseOver)
        {
            return;
        }

        int itemsCount = TelegramsGrid.Items.Count;
        if (itemsCount == 0)
        {
            _lastAutoScrollCount = 0;
            return;
        }

        // Wait if the DataGrid's item container view has not yet synchronized with the ViewModel count.
        if (itemsCount != _subscribedViewModel.DisplayedTelegrams.Count)
            return;

        _lastAutoScrollCount = itemsCount;
        // "??=" assigns _cachedScrollViewer only if it is currently null (null-coalescing assignment).
        _cachedScrollViewer ??= FindVisualChild<ScrollViewer>(TelegramsGrid);
        if (_cachedScrollViewer is not null)
            _cachedScrollViewer.ScrollToBottom();
        else
            TelegramsGrid.ScrollIntoView(TelegramsGrid.Items[itemsCount - 1]);
    }

    /// <summary>
    /// Recursively searches WPF's visual tree under <paramref name="parent"/> for the first child of type <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The <see cref="DependencyObject"/> control type to locate (constrained via <c>where T : DependencyObject</c>).</typeparam>
    /// <param name="parent">The root visual element whose descendants are searched.</param>
    /// <returns>The first matching descendant of type <typeparamref name="T"/>, or <c>null</c> if none exists.</returns>
    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            // Pattern matching "child is T typed" checks the runtime type and binds it to "typed".
            if (child is T typed)
                return typed;

            T? descendant = FindVisualChild<T>(child);
            if (descendant is not null)
                return descendant;
        }
        return null;
    }

    /// <summary>
    /// Listens for <c>IsInspectorExpanded</c> changes on the view model and updates the grid column widths.
    /// </summary>
    /// <param name="sender">The view model raising the event (nullable).</param>
    /// <param name="e">Property change event arguments.</param>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_subscribedViewModel is null)
            return;

        if (e.PropertyName == nameof(EnOceanWorkbenchViewModel.IsInspectorExpanded))
            ApplyInspectorColumnState(_subscribedViewModel.IsInspectorExpanded);
    }

    /// <summary>
    /// Collapses or expands <c>EepInspectorCol</c> while preserving the user's previous width.
    /// </summary>
    /// <param name="isExpanded"><c>true</c> to restore the inspector pane; <c>false</c> to collapse it to 0px.</param>
    private void ApplyInspectorColumnState(bool isExpanded)
    {
        // Keep the main telegram table sized with Star ("1*") so it fills all remaining horizontal space.
        TelegramsCol.Width = new GridLength(1, GridUnitType.Star);

        if (!isExpanded)
        {
            if (EepInspectorCol.ActualWidth >= 220)
                _savedInspectorWidth = EepInspectorCol.ActualWidth;

            EepInspectorCol.MinWidth = 0;
            EepInspectorCol.MaxWidth = 0;
            EepInspectorCol.Width = new GridLength(0, GridUnitType.Pixel);
            return;
        }

        // Restore minimum/maximum drag bounds and apply the clamped saved pixel width.
        EepInspectorCol.MinWidth = 220;
        EepInspectorCol.MaxWidth = 520;
        EepInspectorCol.Width = new GridLength(Math.Clamp(_savedInspectorWidth, 220, 520), GridUnitType.Pixel);
    }
}

