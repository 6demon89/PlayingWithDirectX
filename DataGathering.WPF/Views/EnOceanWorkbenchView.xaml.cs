using System.Windows;
using System.Windows.Controls;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

public partial class EnOceanWorkbenchView : UserControl
{
    public EnOceanWorkbenchView()
    {
        InitializeComponent();
    }

    private void OnSelectErp1Tab(object sender, RoutedEventArgs e)
    {
        if (DataContext is EnOceanWorkbenchViewModel vm)
            vm.SelectedTransmitTabIndex = 0;
    }

    private void OnSelectErp2Tab(object sender, RoutedEventArgs e)
    {
        if (DataContext is EnOceanWorkbenchViewModel vm)
            vm.SelectedTransmitTabIndex = 1;
    }

    private void OnSelectEsp3Tab(object sender, RoutedEventArgs e)
    {
        if (DataContext is EnOceanWorkbenchViewModel vm)
            vm.SelectedTransmitTabIndex = 2;
    }
}

