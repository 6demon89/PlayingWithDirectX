using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using DataGathering.Charts.Controls;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

public partial class ChartWorkspaceView : UserControl
{
    private ChartWorkspaceViewModel? _viewModel;
    private D3DChartHost? _host;

    public ChartWorkspaceView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(DataContext as ChartWorkspaceViewModel);
        SyncChartHostState();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachViewModel(e.NewValue as ChartWorkspaceViewModel);
        SyncChartHostState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnmountChartHost();
    }

    private void AttachViewModel(ChartWorkspaceViewModel? vm)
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
        if (e.PropertyName == nameof(ChartWorkspaceViewModel.ShowNativeChartHost))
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

    private void MountChartHost(ChartWorkspaceViewModel vm)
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

        SetOneWayBinding(host, D3DChartHost.ChartItemCollectionProperty, nameof(ChartWorkspaceViewModel.ActiveChartItems));
        SetOneWayBinding(host, D3DChartHost.ChartTypeProperty, nameof(ChartWorkspaceViewModel.SelectedChartType));
        SetOneWayBinding(host, D3DChartHost.LineThicknessProperty, nameof(ChartWorkspaceViewModel.LineThickness));
        SetOneWayBinding(host, D3DChartHost.ShowGridProperty, nameof(ChartWorkspaceViewModel.ShowGrid));
        SetOneWayBinding(host, D3DChartHost.ShowCrosshairProperty, nameof(ChartWorkspaceViewModel.ShowCrosshair));
        SetOneWayBinding(host, D3DChartHost.ShowMinimapProperty, nameof(ChartWorkspaceViewModel.ShowMinimap));
        SetOneWayBinding(host, D3DChartHost.ShowPerformanceOverlayProperty, nameof(ChartWorkspaceViewModel.ShowPerformanceOverlay));
        SetOneWayBinding(host, D3DChartHost.AutoFitYOnZoomProperty, nameof(ChartWorkspaceViewModel.AutoFitYOnZoom));
        SetOneWayBinding(host, D3DChartHost.InteractionModeProperty, nameof(ChartWorkspaceViewModel.ActiveInteractionMode));
        SetOneWayBinding(host, D3DChartHost.HiddenSeriesKeysProperty, nameof(ChartWorkspaceViewModel.HiddenSeriesKeys));
        SetOneWayBinding(host, D3DChartHost.SeriesFilterVersionProperty, nameof(ChartWorkspaceViewModel.SeriesFilterVersion));
        SetOneWayBinding(host, D3DChartHost.CommandRouterProperty, nameof(ChartWorkspaceViewModel.ChartRouter));
        SetOneWayBinding(host, D3DChartHost.XValueDisplayFormatProperty, nameof(ChartWorkspaceViewModel.XAxisTime));
        SetOneWayBinding(host, D3DChartHost.YValueDisplayFormatProperty, nameof(ChartWorkspaceViewModel.ActiveYAxis));

        BindingOperations.SetBinding(host, D3DChartHost.ZoomLevelDisplayProperty, new Binding(nameof(ChartWorkspaceViewModel.ActiveZoomDisplay))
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
