using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

public partial class EnOceanWorkbenchView : UserControl
{
    private const double CollapsedTransmitHeight = 36;
    private EnOceanWorkbenchViewModel? _subscribedViewModel;
    private double _savedTransmitHeight = 190;
    private double _savedInspectorWidth = 310;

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

    private void AttachViewModel(EnOceanWorkbenchViewModel? vm)
    {
        if (ReferenceEquals(_subscribedViewModel, vm))
            return;

        DetachViewModel();
        if (vm is null)
            return;

        _subscribedViewModel = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        ApplyTransmitRowState(vm.IsTransmitDrawerExpanded);
        ApplyInspectorColumnState(vm.IsInspectorExpanded);
    }

    private void DetachViewModel()
    {
        if (_subscribedViewModel is null)
            return;

        _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribedViewModel = null;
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
            if (TransmitStudioRow.ActualHeight >= 110)
                _savedTransmitHeight = TransmitStudioRow.ActualHeight;

            TransmitStudioRow.MinHeight = CollapsedTransmitHeight;
            TransmitStudioRow.MaxHeight = CollapsedTransmitHeight;
            TransmitStudioRow.Height = new GridLength(CollapsedTransmitHeight, GridUnitType.Pixel);
            return;
        }

        TransmitStudioRow.MinHeight = 110;
        TransmitStudioRow.MaxHeight = 420;
        TransmitStudioRow.Height = new GridLength(Math.Clamp(_savedTransmitHeight, 120, 420), GridUnitType.Pixel);
    }

    private void ApplyInspectorColumnState(bool isExpanded)
    {
        TelegramsCol.Width = new GridLength(1, GridUnitType.Star);

        if (!isExpanded)
        {
            if (EepInspectorCol.ActualWidth >= 210)
                _savedInspectorWidth = EepInspectorCol.ActualWidth;

            EepInspectorCol.MinWidth = 0;
            EepInspectorCol.MaxWidth = 0;
            EepInspectorCol.Width = new GridLength(0, GridUnitType.Pixel);
            return;
        }

        EepInspectorCol.MinWidth = 210;
        EepInspectorCol.MaxWidth = 520;
        EepInspectorCol.Width = new GridLength(Math.Clamp(_savedInspectorWidth, 210, 520), GridUnitType.Pixel);
    }
}
