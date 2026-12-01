// Code-behind for EnOceanSendersView.xaml, which lists discovered EnOcean senders and their EEP profile bindings.
// Bridges a ViewModel request event (ScrollSenderIntoViewRequested) to WPF's ListBox.ScrollIntoView UI method,
// because scrolling a visual container cannot be triggered purely through standard XAML data binding.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the EnOcean senders list <see cref="UserControl"/>.
/// Subscribes to <see cref="EnOceanWorkbenchViewModel.ScrollSenderIntoViewRequested"/> to scroll <c>SendersListBox</c>
/// to a newly selected or highlighted sender.
/// The <c>partial</c> keyword merges this file with the XAML-generated class from EnOceanSendersView.xaml.
/// </summary>
public partial class EnOceanSendersView : UserControl
{
    /// <summary>
    /// Currently attached workbench view model; nullable (<c>?</c>) when the view is detached or DataContext is unset.
    /// </summary>
    private EnOceanWorkbenchViewModel? _subscribedViewModel;

    /// <summary>
    /// Initializes a new instance of <see cref="EnOceanSendersView"/> and subscribes to WPF lifecycle events.
    /// </summary>
    public EnOceanSendersView()
    {
        // InitializeComponent() creates SendersListBox and all XAML elements declared in EnOceanSendersView.xaml.
        InitializeComponent();

        // Track DataContext changes and load/unload so event subscriptions stay clean and leak-free.
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>
    /// Handles the WPF <c>Loaded</c> event when the control enters the visual tree.
    /// </summary>
    /// <param name="sender">The control raising the event.</param>
    /// <param name="e">Routed event arguments supplied by WPF.</param>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // "as EnOceanWorkbenchViewModel" safely casts DataContext without throwing on null or unexpected types.
        AttachViewModel(DataContext as EnOceanWorkbenchViewModel);
    }

    /// <summary>
    /// Handles changes to <see cref="FrameworkElement.DataContext"/>.
    /// </summary>
    /// <param name="sender">The control whose DataContext changed.</param>
    /// <param name="e">Event arguments holding the new DataContext in <c>NewValue</c>.</param>
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachViewModel(e.NewValue as EnOceanWorkbenchViewModel);
    }

    /// <summary>
    /// Handles the WPF <c>Unloaded</c> event by detaching view-model event handlers.
    /// </summary>
    /// <param name="sender">The control raising the event.</param>
    /// <param name="e">Routed event arguments supplied by WPF.</param>
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachViewModel();
    }

    /// <summary>
    /// Subscribes to <see cref="EnOceanWorkbenchViewModel.ScrollSenderIntoViewRequested"/> on <paramref name="vm"/>.
    /// </summary>
    /// <param name="vm">The new view model, or <c>null</c> to only detach the previous one.</param>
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

    /// <summary>
    /// Unsubscribes from the currently tracked view model.
    /// </summary>
    private void DetachViewModel()
    {
        if (_subscribedViewModel is null)
            return;

        _subscribedViewModel.ScrollSenderIntoViewRequested -= OnScrollSenderIntoViewRequested;
        _subscribedViewModel = null;
    }

    /// <summary>
    /// Scrolls <c>SendersListBox</c> so the requested sender card becomes visible in the viewport.
    /// </summary>
    /// <param name="sender">The sender item view model to bring into view.</param>
    private void OnScrollSenderIntoViewRequested(EnOceanSenderViewModel sender)
    {
        // DispatcherPriority.Background waits until WPF finishes laying out any newly added or filtered list items.
        // "() => { ... }" is a C# lambda expression creating an inline Action delegate.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (IsLoaded && SendersListBox.IsVisible && SendersListBox.Items.Contains(sender))
                SendersListBox.ScrollIntoView(sender);
        }));
    }
}

