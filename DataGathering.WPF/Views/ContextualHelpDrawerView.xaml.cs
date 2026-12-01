// Code-behind for ContextualHelpDrawerView.xaml, which displays the collapsible right-hand help drawer in the UI.
// In WPF, a ".xaml.cs" file is paired with a ".xaml" markup file to form one complete UI control.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the contextual help drawer user control.
/// Inherits from <see cref="UserControl"/>, a reusable WPF UI panel whose layout is defined in ContextualHelpDrawerView.xaml.
/// The <c>partial</c> keyword splits this class definition between this file and the XAML-generated file.
/// </summary>
public partial class ContextualHelpDrawerView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="ContextualHelpDrawerView"/> and loads its XAML layout.
    /// </summary>
    public ContextualHelpDrawerView()
    {
        // InitializeComponent() reads the compiled XAML to create and wire up all visual controls defined in ContextualHelpDrawerView.xaml.
        // All interactive data and commands are provided via WPF DataContext binding rather than custom C# event handlers here.
        InitializeComponent();
    }
}

