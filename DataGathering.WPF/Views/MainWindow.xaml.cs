// Code-behind for MainWindow.xaml, the top-level application window hosting the navigation sidebar,
// main BLE/EnOcean workspace, collapsible BLE telegram inspector, and contextual help drawer.
// Coordinates Grid row/column pixel sizes and GridSplitter drag limits when panes are expanded, collapsed, or resized.

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

/// <summary>
/// Interaction logic for the application's main <see cref="Window"/>.
/// Binds <see cref="MainViewModel"/> as <c>DataContext</c> and synchronizes WPF <c>GridLength</c> sizes
/// for the sidebar, bottom BLE inspector, and right-hand help drawer.
/// The <c>partial</c> keyword combines this C# code with the XAML-generated class from MainWindow.xaml.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>
    /// Height in device-independent pixels for the collapsed bottom BLE inspector header bar.
    /// </summary>
    private const double CollapsedInspectorHeight = 36;

    /// <summary>
    /// Initial expanded width in pixels for the left navigation sidebar.
    /// </summary>
    private const double DefaultExpandedSidebarWidth = 248;

    /// <summary>
    /// Width in pixels for the icon-only collapsed navigation rail.
    /// </summary>
    private const double CollapsedSidebarWidth = 48;

    /// <summary>
    /// Width in pixels for the right-hand contextual help drawer when open.
    /// </summary>
    private const double ExpandedHelpDrawerWidth = 276;

    /// <summary>
    /// Root view model injected via dependency injection; <c>readonly</c> ensures it is assigned only in the constructor.
    /// </summary>
    private readonly MainViewModel _viewModel;

    /// <summary>
    /// Remembers the user's preferred expanded height for the bottom BLE inspector across collapse/expand cycles.
    /// </summary>
    private double _savedInspectorHeight = 190;

    /// <summary>
    /// Remembers the user's preferred expanded width for the left sidebar across collapse/expand cycles.
    /// </summary>
    private double _savedSidebarWidth = DefaultExpandedSidebarWidth;

    /// <summary>
    /// Initializes a new instance of <see cref="MainWindow"/> with the application's root <see cref="MainViewModel"/>.
    /// </summary>
    /// <param name="viewModel">The root view model driving all window panes and commands.</param>
    public MainWindow(MainViewModel viewModel)
    {
        // Fail immediately with a clear ArgumentNullException if DI did not supply a MainViewModel.
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        // InitializeComponent() builds the Window layout, named Grid rows/columns, and child views from MainWindow.xaml.
        InitializeComponent();
        // Setting DataContext makes viewModel available to all XAML {Binding ...} expressions inside this Window.
        DataContext = viewModel;

        // Subscribe to view-model property changes and Window.Closed for pane sizing and clean unsubscription.
        _viewModel.PropertyChanged += OnMainViewModelPropertyChanged;
        _viewModel.TelegramInspector.PropertyChanged += OnTelegramInspectorPropertyChanged;
        Closed += OnWindowClosed;

        // Apply initial pane dimensions so the UI matches the view model's starting state immediately.
        ApplyInspectorRowState(_viewModel.TelegramInspector.IsExpanded);
        ApplySidebarState(_viewModel.IsSidebarExpanded);
        ApplyHelpDrawerState(_viewModel.IsHelpDrawerOpen);
    }

    /// <summary>
    /// Handles completion of a drag gesture on the vertical <c>GridSplitter</c> beside the navigation sidebar.
    /// Clamps and remembers the chosen sidebar width while keeping the main workspace column flexible (<c>1*</c>).
    /// </summary>
    /// <param name="sender">The <c>GridSplitter</c> raising the event.</param>
    /// <param name="e">Drag completion event data.</param>
    private void OnSidebarSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_viewModel.IsSidebarExpanded)
            return;

        double clamped = Math.Clamp(SidebarCol.ActualWidth, 200, 340);
        _savedSidebarWidth = clamped;
        SidebarCol.Width = new GridLength(clamped, GridUnitType.Pixel);
        MainWorkspaceCol.Width = new GridLength(1, GridUnitType.Star);
    }

    /// <summary>
    /// Handles completion of a drag gesture on the horizontal <c>GridSplitter</c> above the BLE telegram inspector.
    /// Clamps and remembers the chosen inspector height while keeping the chart row flexible (<c>1*</c>).
    /// </summary>
    /// <param name="sender">The <c>GridSplitter</c> raising the event.</param>
    /// <param name="e">Drag completion event data.</param>
    private void OnInspectorSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_viewModel.TelegramInspector.IsExpanded)
            return;

        double clamped = Math.Clamp(BleInspectorRow.ActualHeight, 100, 480);
        _savedInspectorHeight = clamped;
        BleInspectorRow.Height = new GridLength(clamped, GridUnitType.Pixel);
        BleChartRow.Height = new GridLength(1, GridUnitType.Star);
    }

    /// <summary>
    /// Reacts to property changes on <see cref="MainViewModel"/> to animate/resize the sidebar and help drawer columns.
    /// </summary>
    /// <param name="sender">The view model raising the notification (nullable).</param>
    /// <param name="e">Event arguments identifying the changed property name.</param>
    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsSidebarExpanded))
        {
            ApplySidebarState(_viewModel.IsSidebarExpanded);
        }
        else if (e.PropertyName == nameof(MainViewModel.IsHelpDrawerOpen))
        {
            // On narrower windows (< 1180px), auto-collapse the sidebar when opening the help drawer to preserve workspace width.
            if (_viewModel.IsHelpDrawerOpen && ActualWidth > 0 && ActualWidth < 1180 && _viewModel.IsSidebarExpanded)
                _viewModel.IsSidebarExpanded = false;

            ApplyHelpDrawerState(_viewModel.IsHelpDrawerOpen);
        }
    }

    /// <summary>
    /// Reacts to <see cref="TelegramInspectorViewModel.IsExpanded"/> changes to collapse or expand the bottom inspector row.
    /// </summary>
    /// <param name="sender">The <see cref="TelegramInspectorViewModel"/> raising the event (nullable).</param>
    /// <param name="e">Event arguments identifying the changed property name.</param>
    private void OnTelegramInspectorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TelegramInspectorViewModel.IsExpanded))
            ApplyInspectorRowState(_viewModel.TelegramInspector.IsExpanded);
    }

    /// <summary>
    /// Sets <c>SidebarCol</c> width and drag constraints based on whether the sidebar is expanded or collapsed to the icon rail.
    /// </summary>
    /// <param name="isExpanded"><c>true</c> for full sidebar width; <c>false</c> for the 48px icon rail.</param>
    private void ApplySidebarState(bool isExpanded)
    {
        MainWorkspaceCol.Width = new GridLength(1, GridUnitType.Star);

        if (!isExpanded)
        {
            if (SidebarCol.ActualWidth >= 200)
                _savedSidebarWidth = SidebarCol.ActualWidth;

            SidebarCol.MinWidth = CollapsedSidebarWidth;
            SidebarCol.MaxWidth = CollapsedSidebarWidth;
            SidebarCol.Width = new GridLength(CollapsedSidebarWidth, GridUnitType.Pixel);
            return;
        }

        SidebarCol.MinWidth = 200;
        SidebarCol.MaxWidth = 340;
        SidebarCol.Width = new GridLength(Math.Clamp(_savedSidebarWidth, 200, 340), GridUnitType.Pixel);
    }

    /// <summary>
    /// Opens or closes the right-hand contextual help drawer column (<c>HelpDrawerCol</c>).
    /// </summary>
    /// <param name="isOpen"><c>true</c> to show the 276px help drawer; <c>false</c> to collapse it to 0px.</param>
    private void ApplyHelpDrawerState(bool isOpen)
    {
        MainWorkspaceCol.Width = new GridLength(1, GridUnitType.Star);
        HelpDrawerCol.Width = new GridLength(isOpen ? ExpandedHelpDrawerWidth : 0, GridUnitType.Pixel);
    }

    /// <summary>
    /// Sets <c>BleInspectorRow</c> height and drag bounds based on whether the BLE telegram inspector is expanded.
    /// </summary>
    /// <param name="isExpanded"><c>true</c> to restore the saved inspector height; <c>false</c> to collapse to the 36px header bar.</param>
    private void ApplyInspectorRowState(bool isExpanded)
    {
        BleChartRow.Height = new GridLength(1, GridUnitType.Star);

        if (!isExpanded)
        {
            if (BleInspectorRow.ActualHeight >= 100)
                _savedInspectorHeight = BleInspectorRow.ActualHeight;

            BleInspectorRow.MinHeight = CollapsedInspectorHeight;
            BleInspectorRow.MaxHeight = CollapsedInspectorHeight;
            BleInspectorRow.Height = new GridLength(CollapsedInspectorHeight, GridUnitType.Pixel);
            return;
        }

        BleInspectorRow.MinHeight = 100;
        BleInspectorRow.MaxHeight = 480;
        BleInspectorRow.Height = new GridLength(Math.Clamp(_savedInspectorHeight, 120, 480), GridUnitType.Pixel);
    }

    /// <summary>
    /// Unsubscribes all event handlers when the main window closes to allow clean teardown.
    /// </summary>
    /// <param name="sender">The closing window (nullable).</param>
    /// <param name="e">Empty event data.</param>
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.PropertyChanged -= OnMainViewModelPropertyChanged;
        _viewModel.TelegramInspector.PropertyChanged -= OnTelegramInspectorPropertyChanged;
        Closed -= OnWindowClosed;
    }
}
