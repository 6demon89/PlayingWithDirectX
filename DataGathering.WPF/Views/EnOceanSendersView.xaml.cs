// Code-behind for EnOceanSendersView.xaml, which renders the discovered EnOcean sender directory and alias panel.
// Follows strict zero code-behind MVVM: ListBoxScrollIntoViewBehavior and PulseHighlightBehavior declared
// in XAML handle Locate scrolling and animated visual pulses without code-behind logic.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// View <see cref="UserControl"/> for the EnOcean senders registry and 1-to-1 alias editor.
/// Connects via <c>partial</c> to the XAML layout and behaviors defined in EnOceanSendersView.xaml.
/// </summary>
public partial class EnOceanSendersView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="EnOceanSendersView"/> and loads its XAML layout.
    /// </summary>
    public EnOceanSendersView()
    {
        // InitializeComponent() constructs the virtualized SendersListBox and configuration cards from XAML.
        InitializeComponent();
    }
}
