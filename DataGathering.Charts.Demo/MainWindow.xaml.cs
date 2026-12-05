// MainWindow.xaml.cs: Code-behind for MainWindow.xaml.
// Follows strict zero code-behind MVVM: App.xaml.cs assigns DataContext, WindowLifecycleBehavior
// triggers InitializeCommand on Loaded, and ChartHostInteractionBehavior connects telemetry and mouse
// interaction commands directly in XAML.

using System.Windows;

namespace DataGathering.Charts.Demo;

/// <summary>
/// The main window of the chart benchmark demo application.
/// <c>partial</c> means this C# class merges with the XAML layout defined in <c>MainWindow.xaml</c>.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>
    /// Initializes the window visual elements and bindings declared in <c>MainWindow.xaml</c>.
    /// </summary>
    public MainWindow()
    {
        // InitializeComponent() builds all buttons, grids, D3D charts, and attached behaviors from MainWindow.xaml.
        InitializeComponent();
    }
}
