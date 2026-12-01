// Code-behind for ChartWorkspaceView.xaml, which hosts the main BLE telemetry Direct3D chart workspace.
// Because D3DChartHost uses native Direct3D/HWND rendering resources, this code-behind dynamically mounts,
// binds, and disposes the D3DChartHost only when the view is loaded and the host is toggled visible.

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using DataGathering.Charts.Controls;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the BLE chart workspace <see cref="UserControl"/>.
/// Manages the lifecycle and data-binding wiring of the native <see cref="D3DChartHost"/> viewport inside <c>ChartHostContainer</c>.
/// The <c>partial</c> keyword merges this file with the XAML-generated class from ChartWorkspaceView.xaml.
/// </summary>
public partial class ChartWorkspaceView : UserControl
{
    /// <summary>
    /// Currently attached view model; the trailing <c>?</c> indicates a nullable reference that is <c>null</c> when detached.
    /// </summary>
    private ChartWorkspaceViewModel? _viewModel;

    /// <summary>
    /// Currently mounted Direct3D chart control inside <c>ChartHostContainer</c>, or <c>null</c> when unmounted.
    /// </summary>
    private D3DChartHost? _host;

    /// <summary>
    /// Initializes a new instance of <see cref="ChartWorkspaceView"/> and subscribes to WPF lifecycle events.
    /// </summary>
    public ChartWorkspaceView()
    {
        // InitializeComponent() creates all named XAML elements (such as ChartHostContainer) from ChartWorkspaceView.xaml.
        InitializeComponent();

        // Hook WPF lifecycle events so the native D3D host is synchronized when DataContext changes or the view loads/unloads.
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>
    /// Handles the WPF <c>Loaded</c> event when the control enters the visual tree.
    /// </summary>
    /// <param name="sender">The control raising the event.</param>
    /// <param name="e">Routed event arguments supplied by WPF.</param>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // "as ChartWorkspaceViewModel" safely casts DataContext without throwing if it is null or another type.
        AttachViewModel(DataContext as ChartWorkspaceViewModel);
        SyncChartHostState();
    }

    /// <summary>
    /// Handles changes to WPF's <see cref="FrameworkElement.DataContext"/> property.
    /// </summary>
    /// <param name="sender">The control whose DataContext changed.</param>
    /// <param name="e">Event data containing <c>OldValue</c> and <c>NewValue</c>.</param>
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachViewModel(e.NewValue as ChartWorkspaceViewModel);
        SyncChartHostState();
    }

    /// <summary>
    /// Handles the WPF <c>Unloaded</c> event when the view is removed from the visual tree (for example, switching tabs).
    /// </summary>
    /// <param name="sender">The control raising the event.</param>
    /// <param name="e">Routed event arguments supplied by WPF.</param>
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Tear down the native D3D host immediately to avoid leaking GPU/HWND resources while off-screen.
        UnmountChartHost();
    }

    /// <summary>
    /// Subscribes to property notifications on a new view model and unsubscribes from any previous one.
    /// </summary>
    /// <param name="vm">The new <see cref="ChartWorkspaceViewModel"/>, or <c>null</c> to detach.</param>
    private void AttachViewModel(ChartWorkspaceViewModel? vm)
    {
        // Skip work if the exact same view model object instance is already attached.
        if (ReferenceEquals(_viewModel, vm))
            return;

        // "is not null" is C# pattern matching to safely check before unsubscribing "-=".
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        UnmountChartHost();
        _viewModel = vm;

        if (_viewModel is not null)
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    /// <summary>
    /// Reacts to <see cref="INotifyPropertyChanged.PropertyChanged"/> notifications from the attached view model.
    /// </summary>
    /// <param name="sender">The view model that raised the notification (nullable).</param>
    /// <param name="e">Details including the name of the property that changed.</param>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // "nameof(...)" yields the compile-time property name string safely; remount/unmount when host visibility toggles.
        if (e.PropertyName == nameof(ChartWorkspaceViewModel.ShowNativeChartHost))
            SyncChartHostState();
    }

    /// <summary>
    /// Synchronizes the native <see cref="D3DChartHost"/> existence with view load state and <c>ShowNativeChartHost</c>.
    /// </summary>
    private void SyncChartHostState()
    {
        // Only host the Direct3D control when the view is visible in the visual tree and the view model enables it.
        if (!IsLoaded || _viewModel is null || !_viewModel.ShowNativeChartHost)
        {
            UnmountChartHost();
            return;
        }

        MountChartHost(_viewModel);
    }

    /// <summary>
    /// Instantiates, binds, and inserts a <see cref="D3DChartHost"/> into <c>ChartHostContainer</c>.
    /// </summary>
    /// <param name="vm">The active view model supplying chart data, settings, and command routing.</param>
    private void MountChartHost(ChartWorkspaceViewModel vm)
    {
        // Guard against creating a duplicate host if one is already mounted.
        if (_host is not null)
            return;

        // Object initializer sets initial properties on the newly created D3DChartHost control.
        var host = new D3DChartHost
        {
            DataContext = vm,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ShowLegend = false,
            RenderIndependantlyFromDataFlow = false
        };

        // Wire one-way WPF bindings from the view model properties to the D3DChartHost dependency properties.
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

        // ZoomLevelDisplay uses TwoWay binding so mouse-wheel/drag zoom inside the D3D chart updates the view model text too.
        BindingOperations.SetBinding(host, D3DChartHost.ZoomLevelDisplayProperty, new Binding(nameof(ChartWorkspaceViewModel.ActiveZoomDisplay))
        {
            Mode = BindingMode.TwoWay
        });

        // Attach the host to the named XAML Border/Decorator container and force layout measurement for immediate rendering.
        _host = host;
        ChartHostContainer.Child = host;
        ChartHostContainer.UpdateLayout();
    }

    /// <summary>
    /// Detaches, unbinds, and disposes the active <see cref="D3DChartHost"/> if one is mounted.
    /// </summary>
    private void UnmountChartHost()
    {
        if (_host is null)
            return;

        D3DChartHost host = _host;
        _host = null;
        ChartHostContainer.Child = null;
        // ClearAllBindings detaches all WPF bindings before Dispose() frees native Direct3D resources.
        BindingOperations.ClearAllBindings(host);
        host.Dispose();
    }

    /// <summary>
    /// Helper that attaches a <see cref="BindingMode.OneWay"/> WPF binding from <c>DataContext</c> to a target property.
    /// </summary>
    /// <param name="target">The WPF <see cref="DependencyObject"/> receiving the bound value.</param>
    /// <param name="property">The <see cref="DependencyProperty"/> identifier on <paramref name="target"/>.</param>
    /// <param name="path">The property path on the <c>DataContext</c> view model.</param>
    private static void SetOneWayBinding(DependencyObject target, DependencyProperty property, string path)
    {
        BindingOperations.SetBinding(target, property, new Binding(path)
        {
            Mode = BindingMode.OneWay
        });
    }
}
