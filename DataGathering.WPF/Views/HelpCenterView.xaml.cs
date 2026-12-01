// Code-behind for HelpCenterView.xaml, which displays the full-page in-app documentation and help center.
// In WPF, a ".xaml.cs" file pairs with a ".xaml" markup file to construct the visual control.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the Help Center user control.
/// Inherits from <see cref="UserControl"/>, a reusable WPF UI component whose layout is defined in HelpCenterView.xaml.
/// The <c>partial</c> keyword joins this C# code with the XAML-generated partial class.
/// </summary>
public partial class HelpCenterView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="HelpCenterView"/> and constructs its XAML UI elements.
    /// </summary>
    public HelpCenterView()
    {
        // InitializeComponent() parses the compiled XAML to create and wire up all controls in HelpCenterView.xaml.
        // Help topics and search/navigation state are driven by the bound DataContext view model.
        InitializeComponent();
    }
}

