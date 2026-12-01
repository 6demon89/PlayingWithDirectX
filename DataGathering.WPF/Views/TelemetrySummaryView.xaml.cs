// Code-behind for TelemetrySummaryView.xaml, which displays the top KPI summary strip for live telemetry metrics.
// In WPF, a ".xaml.cs" file pairs with a ".xaml" markup file to form one complete UI control.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the telemetry summary header strip user control.
/// Inherits from <see cref="UserControl"/>, a reusable WPF panel whose KPI cards are defined in TelemetrySummaryView.xaml.
/// The <c>partial</c> keyword merges this file with the XAML compiler's generated partial class.
/// </summary>
public partial class TelemetrySummaryView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="TelemetrySummaryView"/> and builds its XAML visual tree.
    /// </summary>
    public TelemetrySummaryView()
    {
        // InitializeComponent() instantiates and configures all XAML elements declared in TelemetrySummaryView.xaml.
        // Live KPI values and click actions are bound automatically through WPF's DataContext.
        InitializeComponent();
    }
}

