using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

public partial class EnOceanWorkbenchView : UserControl
{
    private const double CollapsedTransmitHeight = 36;
    private EnOceanWorkbenchViewModel? _subscribedViewModel;
    private double _savedTransmitHeight = 204;
    private double _savedInspectorWidth = 320;
    private int _lastAutoScrollCount;

    public EnOceanWorkbenchView()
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

    private void OnTransmitStudioSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_subscribedViewModel is null || !_subscribedViewModel.IsTransmitDrawerExpanded)
            return;

        double clamped = Math.Clamp(TransmitStudioRow.ActualHeight, 115, 420);
        _savedTransmitHeight = clamped;
        TransmitStudioRow.Height = new GridLength(clamped, GridUnitType.Pixel);
        TelegramsRow.Height = new GridLength(1, GridUnitType.Star);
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
        ApplyTransmitRowState(vm.IsTransmitDrawerExpanded);
        ApplyInspectorColumnState(vm.IsInspectorExpanded);
    }

    private void DetachViewModel()
    {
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

        if (count == _lastAutoScrollCount || TelegramsGrid.IsMouseOver)
            return;

        _lastAutoScrollCount = count;
        TelegramsGrid.ScrollIntoView(_subscribedViewModel.DisplayedTelegrams[count - 1]);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_subscribedViewModel is null)
            return;

        if (e.PropertyName == nameof(EnOceanWorkbenchViewModel.IsTransmitDrawerExpanded))
            ApplyTransmitRowState(_subscribedViewModel.IsTransmitDrawerExpanded);
        else if (e.PropertyName == nameof(EnOceanWorkbenchViewModel.IsInspectorExpanded))
            ApplyInspectorColumnState(_subscribedViewModel.IsInspectorExpanded);
    }

    private void ApplyTransmitRowState(bool isExpanded)
    {
        TelegramsRow.Height = new GridLength(1, GridUnitType.Star);

        if (!isExpanded)
        {
            if (TransmitStudioRow.ActualHeight >= 115)
                _savedTransmitHeight = TransmitStudioRow.ActualHeight;

            TransmitStudioRow.MinHeight = CollapsedTransmitHeight;
            TransmitStudioRow.MaxHeight = CollapsedTransmitHeight;
            TransmitStudioRow.Height = new GridLength(CollapsedTransmitHeight, GridUnitType.Pixel);
            return;
        }

        TransmitStudioRow.MinHeight = 115;
        TransmitStudioRow.MaxHeight = 420;
        TransmitStudioRow.Height = new GridLength(Math.Clamp(_savedTransmitHeight, 120, 420), GridUnitType.Pixel);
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
