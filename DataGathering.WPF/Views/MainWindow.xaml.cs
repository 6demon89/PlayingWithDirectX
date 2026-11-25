using System.ComponentModel;
using System.Windows;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Views;

public partial class MainWindow : Window
{
    private const double CollapsedInspectorHeight = 34;
    private readonly MainViewModel _viewModel;
    private double _savedInspectorHeight = 190;

    public MainWindow(MainViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;

        _viewModel.TelegramInspector.PropertyChanged += OnTelegramInspectorPropertyChanged;
        Closed += OnWindowClosed;
        ApplyInspectorRowState(_viewModel.TelegramInspector.IsExpanded);
    }

    private void OnTelegramInspectorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TelegramInspectorViewModel.IsExpanded))
            ApplyInspectorRowState(_viewModel.TelegramInspector.IsExpanded);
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
        _viewModel.TelegramInspector.PropertyChanged -= OnTelegramInspectorPropertyChanged;
        Closed -= OnWindowClosed;
    }
}
