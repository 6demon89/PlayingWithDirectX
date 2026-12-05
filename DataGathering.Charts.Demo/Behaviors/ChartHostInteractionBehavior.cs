// ============================================================================
// File: ChartHostInteractionBehavior.cs
// What it is: A WPF Attached Behavior for D3DChartHost that:
//             1. Connects a ViewModel's ChartTelemetryBridge declaratively in XAML
//                for zero-allocation FPS/frame-time KPI monitoring.
//             2. Forwards interactive chart events (PointClicked, MeasurementChanged,
//                ViewportChanged) into bound ViewModel ICommands.
// Analogy: Like a plug-and-play telemetry harness between the GPU chart control
//          and the ViewModel: no code-behind glue and zero per-frame allocations.
// Who uses it: DataGathering.Charts.Demo/MainWindow.xaml on D3DChartHost.
// C# keywords:
//   - DependencyProperty.RegisterAttached : Extends D3DChartHost from XAML.
//   - Loaded / Unloaded hooks             : Guarantees clean event detach on unload.
// ============================================================================

using System.Windows;
using System.Windows.Input;
using DataGathering.Charts.Controls;
using DataGathering.Charts.Models;

namespace DataGathering.Charts.Demo.Behaviors;

/// <summary>
/// Attached behavior linking <see cref="D3DChartHost"/> interaction events and read-only
/// telemetry metrics (<see cref="ChartTelemetryBridge"/>) declaratively to ViewModel commands.
/// </summary>
/// <remarks>
/// Replaces all direct control references and event subscriptions in <see cref="MainWindow"/> code-behind.
/// </remarks>
public static class ChartHostInteractionBehavior
{
    /// <summary>Internal flag preventing duplicate lifecycle subscriptions on the same <see cref="D3DChartHost"/>.</summary>
    private static readonly DependencyProperty IsHookedProperty =
        DependencyProperty.RegisterAttached(
            "IsHooked",
            typeof(bool),
            typeof(ChartHostInteractionBehavior),
            new PropertyMetadata(false));

    /// <summary>Internal slot remembering the currently attached <see cref="ChartTelemetryBridge"/> for clean detach.</summary>
    private static readonly DependencyProperty AttachedBridgeProperty =
        DependencyProperty.RegisterAttached(
            "AttachedBridge",
            typeof(ChartTelemetryBridge),
            typeof(ChartHostInteractionBehavior),
            new PropertyMetadata(null));

    /// <summary>
    /// Attached property binding a <see cref="ChartTelemetryBridge"/> to receive zero-allocation telemetry
    /// from the <see cref="D3DChartHost"/>.
    /// </summary>
    public static readonly DependencyProperty TelemetryBridgeProperty =
        DependencyProperty.RegisterAttached(
            "TelemetryBridge",
            typeof(ChartTelemetryBridge),
            typeof(ChartHostInteractionBehavior),
            new PropertyMetadata(null, OnTelemetryBridgeChanged));

    /// <summary>Gets the bound <see cref="ChartTelemetryBridge"/> on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="D3DChartHost"/>.</param>
    /// <returns>The attached <see cref="ChartTelemetryBridge"/>, or <c>null</c>.</returns>
    public static ChartTelemetryBridge? GetTelemetryBridge(DependencyObject obj) =>
        (ChartTelemetryBridge?)obj.GetValue(TelemetryBridgeProperty);

    /// <summary>Sets the <see cref="ChartTelemetryBridge"/> on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="D3DChartHost"/>.</param>
    /// <param name="value">Bridge exposed by the ViewModel.</param>
    public static void SetTelemetryBridge(DependencyObject obj, ChartTelemetryBridge? value) =>
        obj.SetValue(TelemetryBridgeProperty, value);

    /// <summary>
    /// Attached command invoked whenever the user clicks or double-clicks a plotted point,
    /// passing <see cref="ChartPointEventArgs"/> as the command parameter.
    /// </summary>
    public static readonly DependencyProperty PointClickedCommandProperty =
        DependencyProperty.RegisterAttached(
            "PointClickedCommand",
            typeof(ICommand),
            typeof(ChartHostInteractionBehavior),
            new PropertyMetadata(null, OnInteractionCommandChanged));

    /// <summary>Gets the command bound to <see cref="D3DChartHost.PointClicked"/>.</summary>
    /// <param name="obj">Target <see cref="D3DChartHost"/>.</param>
    /// <returns>Bound <see cref="ICommand"/>, or <c>null</c>.</returns>
    public static ICommand? GetPointClickedCommand(DependencyObject obj) => (ICommand?)obj.GetValue(PointClickedCommandProperty);

    /// <summary>Sets the command bound to <see cref="D3DChartHost.PointClicked"/>.</summary>
    /// <param name="obj">Target <see cref="D3DChartHost"/>.</param>
    /// <param name="value">Command accepting <see cref="ChartPointEventArgs"/>.</param>
    public static void SetPointClickedCommand(DependencyObject obj, ICommand? value) =>
        obj.SetValue(PointClickedCommandProperty, value);

    /// <summary>
    /// Attached command invoked whenever the ruler measurement changes,
    /// passing nullable <see cref="ChartMeasurement"/> as the command parameter.
    /// </summary>
    public static readonly DependencyProperty MeasurementChangedCommandProperty =
        DependencyProperty.RegisterAttached(
            "MeasurementChangedCommand",
            typeof(ICommand),
            typeof(ChartHostInteractionBehavior),
            new PropertyMetadata(null, OnInteractionCommandChanged));

    /// <summary>Gets the command bound to <see cref="D3DChartHost.MeasurementChanged"/>.</summary>
    /// <param name="obj">Target <see cref="D3DChartHost"/>.</param>
    /// <returns>Bound <see cref="ICommand"/>, or <c>null</c>.</returns>
    public static ICommand? GetMeasurementChangedCommand(DependencyObject obj) =>
        (ICommand?)obj.GetValue(MeasurementChangedCommandProperty);

    /// <summary>Sets the command bound to <see cref="D3DChartHost.MeasurementChanged"/>.</summary>
    /// <param name="obj">Target <see cref="D3DChartHost"/>.</param>
    /// <param name="value">Command accepting nullable <see cref="ChartMeasurement"/>.</param>
    public static void SetMeasurementChangedCommand(DependencyObject obj, ICommand? value) =>
        obj.SetValue(MeasurementChangedCommandProperty, value);

    /// <summary>
    /// Attached command invoked whenever zoom or pan changes the viewport,
    /// passing <see cref="ChartViewportChangedEventArgs"/> as the command parameter.
    /// </summary>
    public static readonly DependencyProperty ViewportChangedCommandProperty =
        DependencyProperty.RegisterAttached(
            "ViewportChangedCommand",
            typeof(ICommand),
            typeof(ChartHostInteractionBehavior),
            new PropertyMetadata(null, OnInteractionCommandChanged));

    /// <summary>Gets the command bound to <see cref="D3DChartHost.ViewportChanged"/>.</summary>
    /// <param name="obj">Target <see cref="D3DChartHost"/>.</param>
    /// <returns>Bound <see cref="ICommand"/>, or <c>null</c>.</returns>
    public static ICommand? GetViewportChangedCommand(DependencyObject obj) =>
        (ICommand?)obj.GetValue(ViewportChangedCommandProperty);

    /// <summary>Sets the command bound to <see cref="D3DChartHost.ViewportChanged"/>.</summary>
    /// <param name="obj">Target <see cref="D3DChartHost"/>.</param>
    /// <param name="value">Command accepting <see cref="ChartViewportChangedEventArgs"/>.</param>
    public static void SetViewportChangedCommand(DependencyObject obj, ICommand? value) =>
        obj.SetValue(ViewportChangedCommandProperty, value);

    /// <summary>Detaches any old telemetry bridge and attaches the new bridge onto <see cref="D3DChartHost"/>.</summary>
    /// <param name="d">Target <see cref="D3DChartHost"/>.</param>
    /// <param name="e">Property change event data.</param>
    private static void OnTelemetryBridgeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not D3DChartHost host)
            return;

        EnsureLifecycleHooks(host);

        if (e.OldValue is ChartTelemetryBridge oldBridge)
            oldBridge.Detach(host);

        if (e.NewValue is ChartTelemetryBridge newBridge)
        {
            host.SetValue(AttachedBridgeProperty, newBridge);
            newBridge.Attach(host);
        }
        else
        {
            host.SetValue(AttachedBridgeProperty, null);
        }
    }

    /// <summary>Ensures event subscriptions on <see cref="D3DChartHost"/> are registered when commands bind.</summary>
    /// <param name="d">Target <see cref="D3DChartHost"/>.</param>
    /// <param name="e">Property change event data.</param>
    private static void OnInteractionCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DChartHost host)
            EnsureLifecycleHooks(host);
    }

    /// <summary>Hooks chart events and <c>Loaded</c>/<c>Unloaded</c> idempotently on <paramref name="host"/>.</summary>
    /// <param name="host">Target <see cref="D3DChartHost"/>.</param>
    private static void EnsureLifecycleHooks(D3DChartHost host)
    {
        if ((bool)host.GetValue(IsHookedProperty))
            return;

        host.SetValue(IsHookedProperty, true);
        host.Loaded += OnHostLoaded;
        host.Unloaded += OnHostUnloaded;
        host.PointClicked += OnHostPointClicked;
        host.MeasurementChanged += OnHostMeasurementChanged;
        host.ViewportChanged += OnHostViewportChanged;
    }

    /// <summary>Re-attaches bridge and interaction handlers if a cached <see cref="D3DChartHost"/> re-enters the visual tree.</summary>
    /// <param name="sender">The loaded <see cref="D3DChartHost"/>.</param>
    /// <param name="e">Routed event data.</param>
    private static void OnHostLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not D3DChartHost host)
            return;

        if (GetTelemetryBridge(host) is ChartTelemetryBridge bridge)
        {
            host.SetValue(AttachedBridgeProperty, bridge);
            bridge.Attach(host);
        }
    }

    /// <summary>Detaches the telemetry bridge when <see cref="D3DChartHost"/> leaves the visual tree.</summary>
    /// <param name="sender">The unloaded <see cref="D3DChartHost"/>.</param>
    /// <param name="e">Routed event data.</param>
    private static void OnHostUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not D3DChartHost host)
            return;

        if (host.GetValue(AttachedBridgeProperty) is ChartTelemetryBridge bridge)
            bridge.Detach(host);
    }

    /// <summary>Forwards <see cref="D3DChartHost.PointClicked"/> to <see cref="PointClickedCommandProperty"/>.</summary>
    /// <param name="sender">The chart raising the click event.</param>
    /// <param name="args">Hit-test point details.</param>
    private static void OnHostPointClicked(object? sender, ChartPointEventArgs args)
    {
        if (sender is not DependencyObject target)
            return;

        ICommand? command = GetPointClickedCommand(target);
        if (command is not null && command.CanExecute(args))
            command.Execute(args);
    }

    /// <summary>Forwards <see cref="D3DChartHost.MeasurementChanged"/> to <see cref="MeasurementChangedCommandProperty"/>.</summary>
    /// <param name="sender">The chart raising the measurement update.</param>
    /// <param name="measurement">Active delta ruler measurement, or <c>null</c>.</param>
    private static void OnHostMeasurementChanged(object? sender, ChartMeasurement? measurement)
    {
        if (sender is not DependencyObject target)
            return;

        ICommand? command = GetMeasurementChangedCommand(target);
        if (command is not null && command.CanExecute(measurement))
            command.Execute(measurement);
    }

    /// <summary>Forwards <see cref="D3DChartHost.ViewportChanged"/> to <see cref="ViewportChangedCommandProperty"/>.</summary>
    /// <param name="sender">The chart raising the viewport update.</param>
    /// <param name="viewport">Updated zoom and Y-range values.</param>
    private static void OnHostViewportChanged(object? sender, ChartViewportChangedEventArgs viewport)
    {
        if (sender is not DependencyObject target)
            return;

        ICommand? command = GetViewportChangedCommand(target);
        if (command is not null && command.CanExecute(viewport))
            command.Execute(viewport);
    }
}

