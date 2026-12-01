// Code-behind for EnOceanDonglesView.xaml, which renders the EnOcean USB dongle discovery and connection management panel.
// In WPF, a ".xaml.cs" file pairs with a ".xaml" markup file to construct the visual control.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the EnOcean dongles management view.
/// Inherits from <see cref="UserControl"/>, a reusable WPF UI component whose controls are defined in EnOceanDonglesView.xaml.
/// The <c>partial</c> keyword allows this C# file and the XAML-generated code to combine into one class.
/// </summary>
public partial class EnOceanDonglesView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="EnOceanDonglesView"/> and constructs its visual tree.
    /// </summary>
    public EnOceanDonglesView()
    {
        // InitializeComponent() instantiates and configures all XAML elements declared in EnOceanDonglesView.xaml.
        // Dongle state and actions flow through the inherited WPF DataContext (MVVM binding).
        InitializeComponent();
    }
}

