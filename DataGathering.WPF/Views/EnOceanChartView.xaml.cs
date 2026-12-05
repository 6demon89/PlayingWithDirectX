// Code-behind for EnOceanChartView.xaml, which renders the Direct3D time-series chart for EnOcean telemetry.
// Follows strict zero code-behind MVVM: LazyChartHostBehavior declared in XAML handles mounting,
// binding, and disposing the native Direct3D D3DChartHost control automatically.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// View <see cref="UserControl"/> for the EnOcean telemetry chart tab.
/// Connects via <c>partial</c> to the XAML layout and bindings defined in EnOceanChartView.xaml.
/// </summary>
public partial class EnOceanChartView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="EnOceanChartView"/> and loads its XAML layout.
    /// </summary>
    public EnOceanChartView()
    {
        // InitializeComponent() constructs the metric pills, legend, and LazyChartHostBehavior-managed D3D viewport.
        InitializeComponent();
    }
}
