// Code-behind for NavigationSidebarView.xaml, which renders the collapsible left-hand navigation rail and connection controls.
// In WPF, a ".xaml.cs" file pairs with a ".xaml" markup file to form one complete UI control.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the left navigation sidebar user control.
/// Inherits from <see cref="UserControl"/>, a reusable WPF panel whose buttons and layout live in NavigationSidebarView.xaml.
/// The <c>partial</c> keyword splits this class between this C# file and the XAML-generated file.
/// </summary>
public partial class NavigationSidebarView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="NavigationSidebarView"/> and loads its XAML layout.
    /// </summary>
    public NavigationSidebarView()
    {
        // InitializeComponent() builds all XAML visual elements defined in NavigationSidebarView.xaml.
        // Navigation commands and sidebar state are bound directly via WPF's DataContext.
        InitializeComponent();
    }
}

