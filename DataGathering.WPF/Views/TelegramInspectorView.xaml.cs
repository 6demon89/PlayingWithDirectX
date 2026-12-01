// Code-behind for TelegramInspectorView.xaml, which displays the expandable bottom BLE telegram inspector table.
// In WPF, a ".xaml.cs" file pairs with a ".xaml" markup file to construct the visual control.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the BLE telegram inspector user control.
/// Inherits from <see cref="UserControl"/>, a reusable WPF panel whose layout is defined in TelegramInspectorView.xaml.
/// The <c>partial</c> keyword merges this file with the XAML-generated partial class.
/// </summary>
public partial class TelegramInspectorView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="TelegramInspectorView"/> and creates its XAML visual tree.
    /// </summary>
    public TelegramInspectorView()
    {
        // InitializeComponent() initializes every control defined in TelegramInspectorView.xaml.
        // Captured telegram rows and filter controls bind to the inherited DataContext view model.
        InitializeComponent();
    }
}

