// MainWindow.xaml.cs: Code-behind for MainWindow.xaml.
// In MVVM (Model-View-ViewModel), code-behind stays minimal: it creates the ViewModel,
// connects it as the window's DataContext so XAML {Binding ...} works, forwards chart mouse
// events into status text, and handles UI-only dialogs like the Save File dialog for PNG export.
using DataGathering.Charts.Demo.ViewModels;
using Microsoft.Win32;
using System.Windows;

namespace DataGathering.Charts.Demo;

/// <summary>
/// The main window of the chart benchmark demo application.
/// <c>partial</c> means this C# class merges with the XAML layout defined in <c>MainWindow.xaml</c>.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>
    /// Gets the <see cref="MainDemoViewModel"/> that holds all UI state, data series, and commands.
    /// Having only <c>get;</c> makes this property read-only after the constructor sets it.
    /// </summary>
    public MainDemoViewModel ViewModel { get; }

    /// <summary>
    /// Initializes the window UI, wires up the <see cref="ViewModel"/>, subscribes to chart interaction
    /// events, and registers load/close lifecycle handlers.
    /// </summary>
    public MainWindow()
    {
        // InitializeComponent() is generated from MainWindow.xaml and creates all buttons, grids, and LabChartHost
        InitializeComponent();
        // Pass this window's UI Dispatcher so background data threads can safely update WPF-bound data
        ViewModel = new MainDemoViewModel(Dispatcher);
        // DataContext tells WPF where {Binding ...} expressions in MainWindow.xaml look for properties/commands
        DataContext = ViewModel;

        // Give the ViewModel a reference to the GPU chart host so it can read FPS, add pins, or clear lines
        ViewModel.AttachLabChart(LabChartHost);
        // Connect the ViewModel's PNG export callback to our SaveFileDialog handler below (method group syntax)
        ViewModel.RequestExportPng = HandleExportPng;

        // Subscribe to PointClicked using a lambda "(_, args) => { ... }" ("_" discards the unused sender parameter)
        LabChartHost.PointClicked += (_, args) =>
        {
            // String interpolation $"..." formats the clicked series name, point index, Y value, and click type
            ViewModel.LastInteractionEventText =
                $"Clicked {args.Hit.SeriesKey} [#{args.Hit.PointIndex:N0}] · Y={args.Hit.Y:0.00} °C ({(args.IsDoubleClick ? "Double-Click" : "Click")})";
        };
        // Subscribe to ruler drag measurements; "m is { } val" safely unwraps a nullable struct when non-null
        LabChartHost.MeasurementChanged += (_, m) =>
        {
            if (m is { } val)
            {
                ViewModel.LastInteractionEventText =
                    $"Ruler: ΔX={val.DeltaX:+0.00;-0.00;0}s · ΔY={val.DeltaY:+0.00;-0.00;0} °C · Slope={val.Slope:0.000}/s";
            }
        };
        // Subscribe to zoom/pan viewport updates and display the current zoom multipliers and Y range
        LabChartHost.ViewportChanged += (_, vp) =>
        {
            ViewModel.LastInteractionEventText =
                $"Viewport: Zoom {vp.ZoomX:0.0}× · {vp.ZoomY:0.0}× | Y=[{vp.MinY:0.0}, {vp.MaxY:0.0}]";
        };

        // Run initial 500K data seeding once the window has finished loading and rendering its visual tree
        Loaded += OnWindowLoaded;
        // Clean up background timers and threads when the user closes the window
        Closed += (_, _) => ViewModel.Dispose();
    }

    /// <summary>
    /// Runs once when the window first appears on screen to seed the initial 500,000 points and start streaming.
    /// <c>async void</c> is acceptable here only because this is a WPF UI event handler.
    /// </summary>
    /// <param name="sender">The window that raised the <c>Loaded</c> event.</param>
    /// <param name="e">WPF routed event arguments.</param>
    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        // Unsubscribe immediately so OnWindowLoaded only runs once
        Loaded -= OnWindowLoaded;
        // "await" pauses here without freezing the UI until seeding completes; ConfigureAwait(true) returns to UI thread
        await ViewModel.InitializeAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Opens a standard Windows Save File dialog and asks <c>LabChartHost</c> to render the chart to a PNG image.
    /// </summary>
    /// <param name="defaultFileName">Suggested file name pre-filled in the dialog.</param>
    private void HandleExportPng(string defaultFileName)
    {
        // Configure the Windows SaveFileDialog with a .png filter
        var dlg = new SaveFileDialog
        {
            FileName = defaultFileName,
            Filter = "PNG Image (*.png)|*.png",
            DefaultExt = ".png"
        };

        // ShowDialog(this) returns nullable bool?; "== true" checks if the user clicked Save instead of Cancel
        if (dlg.ShowDialog(this) == true)
        {
            bool saved = LabChartHost.ExportToPng(dlg.FileName);
            // Update the footer status bar with either the saved path or a notice if the GPU surface wasn't ready
            ViewModel.LastInteractionEventText = saved
                ? $"Exported chart PNG to {dlg.FileName}"
                : "PNG export skipped (chart surface not ready).";
        }
    }
}

