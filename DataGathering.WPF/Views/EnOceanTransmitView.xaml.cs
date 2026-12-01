// Code-behind for EnOceanTransmitView.xaml, which displays the UI for composing and sending EnOcean radio telegrams.
// In WPF, a ".xaml.cs" file pairs with a ".xaml" markup file to build and initialize the control.

using System.Windows.Controls;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the EnOcean transmit/broadcast panel.
/// Inherits from <see cref="UserControl"/>, a reusable WPF panel whose UI elements are declared in EnOceanTransmitView.xaml.
/// The <c>partial</c> keyword merges this file with the XAML compiler's generated partial class.
/// </summary>
public partial class EnOceanTransmitView : UserControl
{
    /// <summary>
    /// Initializes a new instance of <see cref="EnOceanTransmitView"/> and builds its XAML visual tree.
    /// </summary>
    public EnOceanTransmitView()
    {
        // InitializeComponent() loads the compiled XAML and creates every control named in EnOceanTransmitView.xaml.
        // Inputs and send commands are handled declaratively via WPF DataContext bindings.
        InitializeComponent();
    }
}

