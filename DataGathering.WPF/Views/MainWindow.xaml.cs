using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

public partial class MainWindow : Window
{
    private const double CollapsedInspectorHeight = 36;
    private const double DefaultExpandedSidebarWidth = 248;
    private const double CollapsedSidebarWidth = 48;
    private const double ExpandedHelpDrawerWidth = 276;

    private readonly MainViewModel _viewModel;
    private double _savedInspectorHeight = 190;
    private double _savedSidebarWidth = DefaultExpandedSidebarWidth;

    public MainWindow(MainViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;

        _viewModel.PropertyChanged += OnMainViewModelPropertyChanged;
        _viewModel.TelegramInspector.PropertyChanged += OnTelegramInspectorPropertyChanged;
        Closed += OnWindowClosed;

        ApplyInspectorRowState(_viewModel.TelegramInspector.IsExpanded);
        ApplySidebarState(_viewModel.IsSidebarExpanded);
        ApplyHelpDrawerState(_viewModel.IsHelpDrawerOpen);
    }

    private void OnSidebarSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_viewModel.IsSidebarExpanded)
            return;

        double clamped = Math.Clamp(SidebarCol.ActualWidth, 200, 340);
        _savedSidebarWidth = clamped;
        SidebarCol.Width = new GridLength(clamped, GridUnitType.Pixel);
        MainWorkspaceCol.Width = new GridLength(1, GridUnitType.Star);
    }

    private void OnInspectorSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_viewModel.TelegramInspector.IsExpanded)
            return;

        double clamped = Math.Clamp(BleInspectorRow.ActualHeight, 100, 480);
        _savedInspectorHeight = clamped;
        BleInspectorRow.Height = new GridLength(clamped, GridUnitType.Pixel);
        BleChartRow.Height = new GridLength(1, GridUnitType.Star);
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsSidebarExpanded))
        {
            ApplySidebarState(_viewModel.IsSidebarExpanded);
        }
        else if (e.PropertyName == nameof(MainViewModel.IsHelpDrawerOpen))
        {
            if (_viewModel.IsHelpDrawerOpen && ActualWidth > 0 && ActualWidth < 1180 && _viewModel.IsSidebarExpanded)
                _viewModel.IsSidebarExpanded = false;

            ApplyHelpDrawerState(_viewModel.IsHelpDrawerOpen);
        }
    }

    private void OnTelegramInspectorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TelegramInspectorViewModel.IsExpanded))
            ApplyInspectorRowState(_viewModel.TelegramInspector.IsExpanded);
    }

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

    private void ApplyHelpDrawerState(bool isOpen)
    {
        MainWorkspaceCol.Width = new GridLength(1, GridUnitType.Star);
        HelpDrawerCol.Width = new GridLength(isOpen ? ExpandedHelpDrawerWidth : 0, GridUnitType.Pixel);
    }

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

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.PropertyChanged -= OnMainViewModelPropertyChanged;
        _viewModel.TelegramInspector.PropertyChanged -= OnTelegramInspectorPropertyChanged;
        Closed -= OnWindowClosed;
    }
}
