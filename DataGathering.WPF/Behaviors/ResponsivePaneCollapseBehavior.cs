// ============================================================================
// File: ResponsivePaneCollapseBehavior.cs
// What it is: A WPF Attached Behavior that automatically collapses a secondary
//             pane (such as the left sidebar) when another pane (such as the
//             help drawer) opens while the window is narrower than a threshold.
// Analogy: Like folding one leaf of a dining table before opening the other on
//          a small patio so the main workspace never gets squeezed too narrow.
// Who uses it: MainWindow.xaml binds TriggerFlag to IsHelpDrawerOpen and
//              CollapseTargetFlag (TwoWay) to IsSidebarExpanded.
// C# keywords:
//   - SetCurrentValue : Updates a bound DependencyProperty without destroying
//     its XAML TwoWay BindingExpression.
// ============================================================================

using System.Windows;

namespace DataGathering.WPF.Behaviors;

/// <summary>
/// Attached behavior on a <see cref="FrameworkElement"/> (such as a <see cref="Window"/>) that sets
/// <see cref="CollapseTargetFlagProperty"/> to <c>false</c> when <see cref="TriggerFlagProperty"/> flips
/// to <c>true</c> while <see cref="FrameworkElement.ActualWidth"/> is below <see cref="MaxTriggerWidthProperty"/>.
/// </summary>
/// <remarks>
/// Replaces ViewModel property-change subscriptions in code-behind for responsive layout coordination.
/// </remarks>
public static class ResponsivePaneCollapseBehavior
{
    /// <summary>
    /// Attached boolean property bound (OneWay) to the pane flag whose opening triggers the responsive check.
    /// </summary>
    public static readonly DependencyProperty TriggerFlagProperty =
        DependencyProperty.RegisterAttached(
            "TriggerFlag",
            typeof(bool),
            typeof(ResponsivePaneCollapseBehavior),
            new PropertyMetadata(false, OnTriggerFlagChanged));

    /// <summary>Gets the current <see cref="TriggerFlagProperty"/> value on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="FrameworkElement"/>.</param>
    /// <returns><c>true</c> if the trigger pane is open; otherwise <c>false</c>.</returns>
    public static bool GetTriggerFlag(DependencyObject obj) => (bool)obj.GetValue(TriggerFlagProperty);

    /// <summary>Sets the <see cref="TriggerFlagProperty"/> value on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="FrameworkElement"/>.</param>
    /// <param name="value">Whether the trigger pane is open.</param>
    public static void SetTriggerFlag(DependencyObject obj, bool value) => obj.SetValue(TriggerFlagProperty, value);

    /// <summary>
    /// Attached boolean property bound TwoWay to the pane flag that should auto-collapse on narrow layouts.
    /// </summary>
    public static readonly DependencyProperty CollapseTargetFlagProperty =
        DependencyProperty.RegisterAttached(
            "CollapseTargetFlag",
            typeof(bool),
            typeof(ResponsivePaneCollapseBehavior),
            new FrameworkPropertyMetadata(
                false,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>Gets the current <see cref="CollapseTargetFlagProperty"/> value on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="FrameworkElement"/>.</param>
    /// <returns><c>true</c> if the target pane is currently expanded; otherwise <c>false</c>.</returns>
    public static bool GetCollapseTargetFlag(DependencyObject obj) => (bool)obj.GetValue(CollapseTargetFlagProperty);

    /// <summary>Sets the <see cref="CollapseTargetFlagProperty"/> value on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="FrameworkElement"/>.</param>
    /// <param name="value">Whether the target pane is expanded.</param>
    public static void SetCollapseTargetFlag(DependencyObject obj, bool value) => obj.SetValue(CollapseTargetFlagProperty, value);

    /// <summary>
    /// Width threshold in device-independent pixels below which <see cref="CollapseTargetFlagProperty"/> collapses.
    /// </summary>
    public static readonly DependencyProperty MaxTriggerWidthProperty =
        DependencyProperty.RegisterAttached(
            "MaxTriggerWidth",
            typeof(double),
            typeof(ResponsivePaneCollapseBehavior),
            new PropertyMetadata(1180.0));

    /// <summary>Gets the maximum width threshold for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="FrameworkElement"/>.</param>
    /// <returns>Width threshold in pixels.</returns>
    public static double GetMaxTriggerWidth(DependencyObject obj) => (double)obj.GetValue(MaxTriggerWidthProperty);

    /// <summary>Sets the maximum width threshold for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="FrameworkElement"/>.</param>
    /// <param name="value">Width threshold in pixels.</param>
    public static void SetMaxTriggerWidth(DependencyObject obj, double value) => obj.SetValue(MaxTriggerWidthProperty, value);

    /// <summary>
    /// Collapses <see cref="CollapseTargetFlagProperty"/> when <see cref="TriggerFlagProperty"/> opens on a narrow window.
    /// </summary>
    /// <param name="d">Target <see cref="FrameworkElement"/>.</param>
    /// <param name="e">Old and new boolean values.</param>
    private static void OnTriggerFlagChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
            return;

        if (e.NewValue is not true || e.OldValue is true)
            return;

        double maxWidth = GetMaxTriggerWidth(element);
        if (element.ActualWidth > 0 && element.ActualWidth < maxWidth && GetCollapseTargetFlag(element))
        {
            // SetCurrentValue updates the TwoWay binding source cleanly without overwriting the Binding itself.
            element.SetCurrentValue(CollapseTargetFlagProperty, false);
        }
    }
}

