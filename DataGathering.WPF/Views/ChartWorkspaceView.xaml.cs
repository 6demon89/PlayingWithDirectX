// Code-behind for ChartWorkspaceView.xaml, which renders the BLE telemetry chart workspace.
// Follows strict zero code-behind MVVM: LazyChartHostBehavior declared in XAML handles mounting,
// binding, and disposing the native Direct3D D3DChartHost control automatically.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// View <see cref="UserControl"/> for the BLE telemetry chart workspace.
/// Connects via <c>partial</c> to the XAML layout and bindings defined in ChartWorkspaceView.xaml.
/// </summary>
public partial class ChartWorkspaceView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="ChartWorkspaceView"/> and loads its XAML layout.
    /// </summary>
    public ChartWorkspaceView()
    {
        // InitializeComponent() constructs the toolbar, popup options, and LazyChartHostBehavior-managed D3D viewport.
        InitializeComponent();
    }
}
