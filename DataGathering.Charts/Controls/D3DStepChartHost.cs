// D3DStepChartHost.cs: Pre-configured GPU-accelerated step (staircase) chart WPF control, with a toggleable
// `FillArea` property to switch between hollow staircase outlines and shaded step areas.
// Think of it like a digital logic or thermostat graph that holds each value flat until the next reading arrives,
// jumping vertically like stair steps instead of drawing diagonal slopes.
// Fits in DataGathering.Charts.Controls as a specialized subclass of `D3DChartHost` for XAML data binding.
// C# keywords used: `public`, `class`, `: D3DChartHost` (inheritance), `static readonly` (`DependencyProperty`),
// lambda expression `(d, e) => ...`, and ternary operator `?:`.

using DataGathering.Charts.Models;
using System.Windows;

namespace DataGathering.Charts.Controls;

/// <summary>
/// Pre-configured GPU step (staircase) chart control, optionally filling the area beneath each horizontal step.
/// </summary>
/// <remarks>
/// Exposes the WPF <see cref="FillArea"/> dependency property so XAML bindings or setters can toggle between
/// <see cref="ChartSeriesType.StepLine"/> and <see cref="ChartSeriesType.StepArea"/>.
/// </remarks>
public class D3DStepChartHost : D3DChartHost
{
    /// <summary>
    /// Gets or sets whether the region beneath the staircase line is shaded (<c>true</c> = <see cref="ChartSeriesType.StepArea"/>, <c>false</c> = <see cref="ChartSeriesType.StepLine"/>).
    /// </summary>
    public bool FillArea
    {
        get => (bool)GetValue(FillAreaProperty);
        set => SetValue(FillAreaProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="FillArea"/> WPF <see cref="DependencyProperty"/>; toggling it switches <see cref="D3DChartHost.ChartType"/> automatically via a lambda callback.
    /// </summary>
    public static readonly DependencyProperty FillAreaProperty =
        DependencyProperty.Register(
            nameof(FillArea),
            typeof(bool),
            typeof(D3DStepChartHost),
            new PropertyMetadata(false, (d, e) =>
            {
                // Ternary operator (`cond ? a : b`) chooses StepArea when FillArea is true, or StepLine when false.
                if (d is D3DStepChartHost host)
                    host.ChartType = (bool)e.NewValue ? ChartSeriesType.StepArea : ChartSeriesType.StepLine;
            }));

    /// <summary>
    /// Initializes a new <see cref="D3DStepChartHost"/> defaulting to unfilled <see cref="ChartSeriesType.StepLine"/>.
    /// </summary>
    public D3DStepChartHost()
    {
        // Start in unfilled staircase mode unless FillArea is enabled.
        ChartType = ChartSeriesType.StepLine;
    }
}
