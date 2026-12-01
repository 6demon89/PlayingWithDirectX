// Code-behind for EnOceanWorkbenchView.xaml, which hosts the top-level EnOcean workspace tabs and sub-views.
// In WPF, a ".xaml.cs" file pairs with a ".xaml" markup file to form one complete UI control.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the main EnOcean workbench container view.
/// Inherits from <see cref="UserControl"/>, a reusable WPF UI panel whose layout is defined in EnOceanWorkbenchView.xaml.
/// The <c>partial</c> keyword combines this class with the auto-generated code from the XAML file.
/// </summary>
public partial class EnOceanWorkbenchView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="EnOceanWorkbenchView"/> and loads its XAML layout.
    /// </summary>
    public EnOceanWorkbenchView()
    {
        // InitializeComponent() builds the visual tree defined in EnOceanWorkbenchView.xaml.
        // Tab selection and sub-view state are bound automatically through WPF's DataContext.
        InitializeComponent();
    }
}
