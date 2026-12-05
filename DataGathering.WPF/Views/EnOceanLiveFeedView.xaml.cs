// Code-behind for EnOceanLiveFeedView.xaml, which displays the virtualized live telegram DataGrid and EEP inspector.
// Follows strict zero code-behind MVVM: DataGridAutoScrollBehavior and CollapsibleGridColumnBehavior declared
// in XAML handle deferred auto-scrolling and resizable inspector pane persistence.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// View <see cref="UserControl"/> for the EnOcean live telegram feed workspace.
/// Connects via <c>partial</c> to the XAML layout and behaviors defined in EnOceanLiveFeedView.xaml.
/// </summary>
public partial class EnOceanLiveFeedView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="EnOceanLiveFeedView"/> and loads its XAML layout.
    /// </summary>
    public EnOceanLiveFeedView()
    {
        // InitializeComponent() constructs the virtualized DataGrid, splitter, and attached behaviors from XAML.
        InitializeComponent();
    }
}
