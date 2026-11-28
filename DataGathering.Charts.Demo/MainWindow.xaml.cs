using DataGathering.Charts.Demo.ViewModels;
using Microsoft.Win32;
using System.Windows;

namespace DataGathering.Charts.Demo;

public partial class MainWindow : Window
{
    public MainDemoViewModel ViewModel { get; }

    public MainWindow()
    {
        InitializeComponent();
        ViewModel = new MainDemoViewModel(Dispatcher);
        DataContext = ViewModel;

        ViewModel.AttachLabChart(LabChartHost);
        ViewModel.RequestExportPng = HandleExportPng;

        LabChartHost.PointClicked += (_, args) =>
        {
            ViewModel.LastInteractionEventText =
                $"Clicked {args.Hit.SeriesKey} [#{args.Hit.PointIndex:N0}] · Y={args.Hit.Y:0.00} °C ({(args.IsDoubleClick ? "Double-Click" : "Click")})";
        };
        LabChartHost.MeasurementChanged += (_, m) =>
        {
            if (m is { } val)
            {
                ViewModel.LastInteractionEventText =
                    $"Ruler: ΔX={val.DeltaX:+0.00;-0.00;0}s · ΔY={val.DeltaY:+0.00;-0.00;0} °C · Slope={val.Slope:0.000}/s";
            }
        };
        LabChartHost.ViewportChanged += (_, vp) =>
        {
            ViewModel.LastInteractionEventText =
                $"Viewport: Zoom {vp.ZoomX:0.0}× · {vp.ZoomY:0.0}× | Y=[{vp.MinY:0.0}, {vp.MaxY:0.0}]";
        };

        Loaded += OnWindowLoaded;
        Closed += (_, _) => ViewModel.Dispose();
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnWindowLoaded;
        await ViewModel.InitializeAsync().ConfigureAwait(true);
    }

    private void HandleExportPng(string defaultFileName)
    {
        var dlg = new SaveFileDialog
        {
            FileName = defaultFileName,
            Filter = "PNG Image (*.png)|*.png",
            DefaultExt = ".png"
        };

        if (dlg.ShowDialog(this) == true)
        {
            bool saved = LabChartHost.ExportToPng(dlg.FileName);
            ViewModel.LastInteractionEventText = saved
                ? $"Exported chart PNG to {dlg.FileName}"
                : "PNG export skipped (chart surface not ready).";
        }
    }
}

