using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

public partial class EnOceanLiveFeedView : UserControl
{
    private EnOceanWorkbenchViewModel? _subscribedViewModel;
    private double _savedInspectorWidth = 320;
    private int _lastAutoScrollCount;
    private bool _isAutoScrollPending;
    private ScrollViewer? _cachedScrollViewer;

    public EnOceanLiveFeedView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(DataContext as EnOceanWorkbenchViewModel);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachViewModel(e.NewValue as EnOceanWorkbenchViewModel);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _cachedScrollViewer = null;
        _isAutoScrollPending = false;
        DetachViewModel();
    }

    private void OnEepInspectorSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_subscribedViewModel is null || !_subscribedViewModel.IsInspectorExpanded)
            return;

        double clamped = Math.Clamp(EepInspectorCol.ActualWidth, 220, 520);
        _savedInspectorWidth = clamped;
        EepInspectorCol.Width = new GridLength(clamped, GridUnitType.Pixel);
        TelegramsCol.Width = new GridLength(1, GridUnitType.Star);
    }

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

    private void DetachViewModel()
    {
        _isAutoScrollPending = false;
        if (_subscribedViewModel is null)
            return;

        _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribedViewModel.DisplayedTelegrams.CollectionChanged -= OnTelegramsCollectionChanged;
        _subscribedViewModel = null;
    }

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

        if (!_subscribedViewModel.IsAutoScrollEnabled || _subscribedViewModel.IsCapturePaused)
            return;

        if (!IsLoaded || !TelegramsGrid.IsVisible || TelegramsGrid.IsMouseOver)
            return;

        if (count == _lastAutoScrollCount || _isAutoScrollPending)
            return;

        // Defer until after WPF's ListCollectionView and ItemContainerGenerator finish processing the Reset
        _isAutoScrollPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ExecuteDeferredAutoScroll));
    }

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

        if (itemsCount != _subscribedViewModel.DisplayedTelegrams.Count)
            return;

        _lastAutoScrollCount = itemsCount;
        _cachedScrollViewer ??= FindVisualChild<ScrollViewer>(TelegramsGrid);
        if (_cachedScrollViewer is not null)
            _cachedScrollViewer.ScrollToBottom();
        else
            TelegramsGrid.ScrollIntoView(TelegramsGrid.Items[itemsCount - 1]);
    }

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

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_subscribedViewModel is null)
            return;

        if (e.PropertyName == nameof(EnOceanWorkbenchViewModel.IsInspectorExpanded))
            ApplyInspectorColumnState(_subscribedViewModel.IsInspectorExpanded);
    }

    private void ApplyInspectorColumnState(bool isExpanded)
    {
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

        EepInspectorCol.MinWidth = 220;
        EepInspectorCol.MaxWidth = 520;
        EepInspectorCol.Width = new GridLength(Math.Clamp(_savedInspectorWidth, 220, 520), GridUnitType.Pixel);
    }
}

