using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

public partial class EnOceanSendersView : UserControl
{
    private EnOceanWorkbenchViewModel? _subscribedViewModel;

    public EnOceanSendersView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(DataContext as EnOceanWorkbenchViewModel);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachViewModel(e.NewValue as EnOceanWorkbenchViewModel);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachViewModel();
    }

    private void AttachViewModel(EnOceanWorkbenchViewModel? vm)
    {
        if (ReferenceEquals(_subscribedViewModel, vm))
            return;

        DetachViewModel();
        if (vm is null)
            return;

        _subscribedViewModel = vm;
        vm.ScrollSenderIntoViewRequested += OnScrollSenderIntoViewRequested;
    }

    private void DetachViewModel()
    {
        if (_subscribedViewModel is null)
            return;

        _subscribedViewModel.ScrollSenderIntoViewRequested -= OnScrollSenderIntoViewRequested;
        _subscribedViewModel = null;
    }

    private void OnScrollSenderIntoViewRequested(EnOceanSenderViewModel sender)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (IsLoaded && SendersListBox.IsVisible && SendersListBox.Items.Contains(sender))
                SendersListBox.ScrollIntoView(sender);
        }));
    }
}

