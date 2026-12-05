// Code-behind for MainWindow.xaml, the top-level application window hosting the navigation sidebar,
// main BLE/EnOcean workspace, collapsible BLE telegram inspector, and contextual help drawer.
// Follows strict zero code-behind MVVM: App.xaml.cs assigns DataContext, and XAML attached behaviors
// handle Grid row/column sizing, GridSplitter persistence, and responsive pane collapse.

using System.Windows;

namespace DataGathering.WPF.Views;

/// <summary>
/// Top-level WPF <see cref="Window"/> for the DataGathering telemetry desktop application.
/// Inherits from <see cref="Window"/> and connects via the <c>partial</c> keyword to MainWindow.xaml.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>
    /// Initializes a new instance of <see cref="MainWindow"/> and builds its XAML visual tree.
    /// </summary>
    public MainWindow()
    {
        // InitializeComponent() creates all named XAML controls, bindings, and attached behaviors from MainWindow.xaml.
        InitializeComponent();
    }
}
