// Code-behind for EnOceanChartView.xaml, which hosts the Direct3D time-series chart for EnOcean sensor telemetry.
// Like ChartWorkspaceView, it dynamically mounts and disposes D3DChartHost based on load state and ShowNativeChartHost
// so GPU/Direct3D resources are only allocated while the EnOcean chart tab is active and ready.

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using DataGathering.Charts.Controls;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the EnOcean chart <see cref="UserControl"/>.
/// Manages creation, WPF property bindings, and cleanup of the native <see cref="D3DChartHost"/> inside <c>ChartHostContainer</c>.
/// The <c>partial</c> keyword combines this file with the XAML-generated class from EnOceanChartView.xaml.
/// </summary>
public partial class EnOceanChartView : UserControl
{
    /// <summary>
    /// Currently attached EnOcean chart view model; nullable (<c>?</c>) because DataContext may be unset or detached.
    /// </summary>
    private EnOceanChartViewModel? _viewModel;

    /// <summary>
    /// Currently mounted Direct3D chart control, or <c>null</c> when unmounted.
    /// </summary>
    private D3DChartHost? _host;

    /// <summary>
    /// Initializes a new instance of <see cref="EnOceanChartView"/> and hooks WPF lifecycle events.
    /// </summary>
    public EnOceanChartView()
    {
        // InitializeComponent() parses the compiled XAML to create ChartHostContainer and surrounding UI controls.
        InitializeComponent();

        // Listen for DataContext swaps, visual tree loading, and unloading to keep the D3D viewport lifecycle in sync.
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>
    /// Handles the WPF <c>Loaded</c> event when the view enters the active visual tree.
    /// </summary>
    /// <param name="sender">The control raising the event.</param>
    /// <param name="e">Routed event arguments supplied by WPF.</param>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // "as EnOceanChartViewModel" safely casts DataContext to the expected view model type (yielding null otherwise).
        AttachViewModel(DataContext as EnOceanChartViewModel);
        SyncChartHostState();
    }

    /// <summary>
    /// Handles changes to WPF's <see cref="FrameworkElement.DataContext"/> property.
    /// </summary>
    /// <param name="sender">The control whose DataContext changed.</param>
    /// <param name="e">Event arguments carrying the new DataContext in <c>NewValue</c>.</param>
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachViewModel(e.NewValue as EnOceanChartViewModel);
        SyncChartHostState();
    }

    /// <summary>
    /// Handles the WPF <c>Unloaded</c> event when the view leaves the visual tree.
    /// </summary>
    /// <param name="sender">The control raising the event.</param>
    /// <param name="e">Routed event arguments supplied by WPF.</param>
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Dispose the native Direct3D host whenever the control is hidden/unloaded.
        UnmountChartHost();
    }

    /// <summary>
    /// Connects property-change tracking to <paramref name="vm"/> after detaching any previous view model.
    /// </summary>
    /// <param name="vm">The new <see cref="EnOceanChartViewModel"/>, or <c>null</c> to detach.</param>
    private void AttachViewModel(EnOceanChartViewModel? vm)
    {
        // Avoid redundant work if the same view model reference is already attached.
        if (ReferenceEquals(_viewModel, vm))
            return;

        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        UnmountChartHost();
        _viewModel = vm;

        if (_viewModel is not null)
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    /// <summary>
    /// Responds to <see cref="INotifyPropertyChanged.PropertyChanged"/> events from the view model.
    /// </summary>
    /// <param name="sender">The view model raising the event (nullable).</param>
    /// <param name="e">Event data identifying which property changed.</param>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Mount or unmount the native D3D viewport whenever ShowNativeChartHost changes.
        if (e.PropertyName == nameof(EnOceanChartViewModel.ShowNativeChartHost))
            SyncChartHostState();
    }

    /// <summary>
    /// Ensures the <see cref="D3DChartHost"/> is mounted if and only if the view is loaded and <c>ShowNativeChartHost</c> is true.
    /// </summary>
    private void SyncChartHostState()
    {
        if (!IsLoaded || _viewModel is null || !_viewModel.ShowNativeChartHost)
        {
            UnmountChartHost();
            return;
        }

        MountChartHost(_viewModel);
    }

    /// <summary>
    /// Creates, binds, and mounts a <see cref="D3DChartHost"/> inside <c>ChartHostContainer</c>.
    /// </summary>
    /// <param name="vm">The view model providing EnOcean series data, chart options, and zoom/pan routing.</param>
    private void MountChartHost(EnOceanChartViewModel vm)
    {
        if (_host is not null)
            return;

        // Configure the native Direct3D chart host to fill its container without a built-in legend.
        var host = new D3DChartHost
        {
            DataContext = vm,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ShowLegend = false,
            RenderIndependantlyFromDataFlow = false
        };

        // Bind EnOcean chart data series and visual/interaction properties one-way from the view model.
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

        // Two-way binding keeps the zoom indicator text in sync when the user zooms inside the chart.
        BindingOperations.SetBinding(host, D3DChartHost.ZoomLevelDisplayProperty, new Binding(nameof(EnOceanChartViewModel.ActiveZoomDisplay))
        {
            Mode = BindingMode.TwoWay
        });

        _host = host;
        ChartHostContainer.Child = host;
        ChartHostContainer.UpdateLayout();
    }

    /// <summary>
    /// Removes, unbinds, and disposes the active <see cref="D3DChartHost"/> if present.
    /// </summary>
    private void UnmountChartHost()
    {
        if (_host is null)
            return;

        D3DChartHost host = _host;
        _host = null;
        ChartHostContainer.Child = null;
        // Clear bindings first so WPF no longer references the disposed control.
        BindingOperations.ClearAllBindings(host);
        host.Dispose();
    }

    /// <summary>
    /// Attaches a <see cref="BindingMode.OneWay"/> WPF binding from the control's <c>DataContext</c> to a dependency property.
    /// </summary>
    /// <param name="target">The WPF object whose property is being bound.</param>
    /// <param name="property">The target <see cref="DependencyProperty"/>.</param>
    /// <param name="path">The source property name on <c>DataContext</c>.</param>
    private static void SetOneWayBinding(DependencyObject target, DependencyProperty property, string path)
    {
        BindingOperations.SetBinding(target, property, new Binding(path)
        {
            Mode = BindingMode.OneWay
        });
    }
}

