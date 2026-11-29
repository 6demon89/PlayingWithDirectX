using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using DataGathering.Charts.Controls;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

public partial class EnOceanChartView : UserControl
{
    private EnOceanChartViewModel? _viewModel;
    private D3DChartHost? _host;

    public EnOceanChartView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(DataContext as EnOceanChartViewModel);
        SyncChartHostState();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachViewModel(e.NewValue as EnOceanChartViewModel);
        SyncChartHostState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnmountChartHost();
    }

    private void AttachViewModel(EnOceanChartViewModel? vm)
    {
        if (ReferenceEquals(_viewModel, vm))
            return;

        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        UnmountChartHost();
        _viewModel = vm;

        if (_viewModel is not null)
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EnOceanChartViewModel.ShowNativeChartHost))
            SyncChartHostState();
    }

    private void SyncChartHostState()
    {
        if (!IsLoaded || _viewModel is null || !_viewModel.ShowNativeChartHost)
        {
            UnmountChartHost();
            return;
        }

        MountChartHost(_viewModel);
    }

    private void MountChartHost(EnOceanChartViewModel vm)
    {
        if (_host is not null)
            return;

        var host = new D3DChartHost
        {
            DataContext = vm,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ShowLegend = false,
            RenderIndependantlyFromDataFlow = false
        };

        SetOneWayBinding(host, D3DChartHost.SeriesCollectionProperty, nameof(EnOceanChartViewModel.ActiveSeries));
        SetOneWayBinding(host, D3DChartHost.ChartTypeProperty, nameof(EnOceanChartViewModel.SelectedChartType));
        SetOneWayBinding(host, D3DChartHost.LineThicknessProperty, nameof(EnOceanChartViewModel.LineThickness));
        SetOneWayBinding(host, D3DChartHost.ShowGridProperty, nameof(EnOceanChartViewModel.ShowGrid));
        SetOneWayBinding(host, D3DChartHost.ShowCrosshairProperty, nameof(EnOceanChartViewModel.ShowCrosshair));
        SetOneWayBinding(host, D3DChartHost.ShowMinimapProperty, nameof(EnOceanChartViewModel.ShowMinimap));
        SetOneWayBinding(host, D3DChartHost.ShowPerformanceOverlayProperty, nameof(EnOceanChartViewModel.ShowPerformanceOverlay));
        SetOneWayBinding(host, D3DChartHost.AutoFitYOnZoomProperty, nameof(EnOceanChartViewModel.AutoFitYOnZoom));
        SetOneWayBinding(host, D3DChartHost.InteractionModeProperty, nameof(EnOceanChartViewModel.ActiveInteractionMode));
        SetOneWayBinding(host, D3DChartHost.CommandRouterProperty, nameof(EnOceanChartViewModel.ChartRouter));
        SetOneWayBinding(host, D3DChartHost.XValueDisplayFormatProperty, nameof(EnOceanChartViewModel.XAxisTime));
        SetOneWayBinding(host, D3DChartHost.YValueDisplayFormatProperty, nameof(EnOceanChartViewModel.ActiveYAxis));

        BindingOperations.SetBinding(host, D3DChartHost.ZoomLevelDisplayProperty, new Binding(nameof(EnOceanChartViewModel.ActiveZoomDisplay))
        {
            Mode = BindingMode.TwoWay
        });

        _host = host;
        ChartHostContainer.Child = host;
        ChartHostContainer.UpdateLayout();
    }

    private void UnmountChartHost()
    {
        if (_host is null)
            return;

        D3DChartHost host = _host;
        _host = null;
        ChartHostContainer.Child = null;
        BindingOperations.ClearAllBindings(host);
        host.Dispose();
    }

    private static void SetOneWayBinding(DependencyObject target, DependencyProperty property, string path)
    {
        BindingOperations.SetBinding(target, property, new Binding(path)
        {
            Mode = BindingMode.OneWay
        });
    }
}

