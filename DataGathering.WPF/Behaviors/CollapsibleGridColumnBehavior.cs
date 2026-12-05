// ============================================================================
// File: CollapsibleGridColumnBehavior.cs
// What it is: A WPF Attached Behavior for Grid ColumnDefinitions and their
//             paired GridSplitter controls that collapses/expands sidebars or
//             inspector drawers cleanly while remembering user-resized widths.
// Analogy: Like a folding desk leaf with a locking latch: when you fold it away
//          it shrinks neatly to its stowed size (0px or 48px icon rail), and
//          when you unfold it again it pops back to the exact width you liked.
// Who uses it: MainWindow.xaml (left sidebar + right help drawer) and
//              EnOceanLiveFeedView.xaml (right EEP inspector pane).
// C# keywords:
//   - DependencyProperty.RegisterAttached : Lets XAML attach custom properties
//     onto standard WPF classes such as ColumnDefinition and GridSplitter.
//   - Math.Clamp(val, min, max)           : Keeps widths safely within bounds.
// ============================================================================

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DataGathering.WPF.Behaviors;

/// <summary>
/// Attached behavior that synchronizes a <see cref="ColumnDefinition"/> width, <c>MinWidth</c>,
/// and <c>MaxWidth</c> with a bound boolean expanded flag, and persists user drag sizes from a paired
/// <see cref="GridSplitter"/>.
/// </summary>
/// <remarks>
/// Uses nullable <see cref="IsExpandedProperty"/> (<c>bool?</c>) defaulting to <c>null</c> so the
/// very first data-binding update (whether <c>true</c> or <c>false</c>) triggers layout sizing immediately.
/// </remarks>
public static class CollapsibleGridColumnBehavior
{
    /// <summary>
    /// Internal slot storing the user's last valid expanded pixel width across collapse/expand cycles.
    /// </summary>
    private static readonly DependencyProperty SavedWidthProperty =
        DependencyProperty.RegisterAttached(
            "SavedWidth",
            typeof(double),
            typeof(CollapsibleGridColumnBehavior),
            new PropertyMetadata(double.NaN));

    /// <summary>
    /// Internal slot tracking the previously applied expanded state to decide when to snapshot <c>ActualWidth</c>.
    /// </summary>
    private static readonly DependencyProperty LastIsExpandedProperty =
        DependencyProperty.RegisterAttached(
            "LastIsExpanded",
            typeof(bool?),
            typeof(CollapsibleGridColumnBehavior),
            new PropertyMetadata(null));

    /// <summary>
    /// Internal flag preventing duplicate <c>DragCompleted</c> subscriptions on the same <see cref="GridSplitter"/>.
    /// </summary>
    private static readonly DependencyProperty IsSplitterHookedProperty =
        DependencyProperty.RegisterAttached(
            "IsSplitterHooked",
            typeof(bool),
            typeof(CollapsibleGridColumnBehavior),
            new PropertyMetadata(false));

    /// <summary>
    /// Public attached property on <see cref="ColumnDefinition"/> bound to the ViewModel's expanded flag.
    /// </summary>
    public static readonly DependencyProperty IsExpandedProperty =
        DependencyProperty.RegisterAttached(
            "IsExpanded",
            typeof(bool?),
            typeof(CollapsibleGridColumnBehavior),
            new PropertyMetadata(null, OnColumnPropertyChanged));

    /// <summary>Gets the current <see cref="IsExpandedProperty"/> value on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <returns><c>true</c> if expanded, <c>false</c> if collapsed, or <c>null</c> if unset.</returns>
    public static bool? GetIsExpanded(DependencyObject obj) => (bool?)obj.GetValue(IsExpandedProperty);

    /// <summary>Sets the <see cref="IsExpandedProperty"/> value on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <param name="value">Expanded state (<c>true</c>/<c>false</c>/<c>null</c>).</param>
    public static void SetIsExpanded(DependencyObject obj, bool? value) => obj.SetValue(IsExpandedProperty, value);

    /// <summary>
    /// Pixel width applied when <see cref="IsExpandedProperty"/> is <c>false</c> (for example <c>0</c> or <c>48</c>).
    /// </summary>
    public static readonly DependencyProperty CollapsedWidthProperty =
        DependencyProperty.RegisterAttached(
            "CollapsedWidth",
            typeof(double),
            typeof(CollapsibleGridColumnBehavior),
            new PropertyMetadata(0.0, OnColumnPropertyChanged));

    /// <summary>Gets the collapsed pixel width for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <returns>Width in device-independent pixels when collapsed.</returns>
    public static double GetCollapsedWidth(DependencyObject obj) => (double)obj.GetValue(CollapsedWidthProperty);

    /// <summary>Sets the collapsed pixel width for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <param name="value">Width in device-independent pixels when collapsed.</param>
    public static void SetCollapsedWidth(DependencyObject obj, double value) => obj.SetValue(CollapsedWidthProperty, value);

    /// <summary>
    /// Initial pixel width used the first time the column opens before the user drags a custom width.
    /// </summary>
    public static readonly DependencyProperty DefaultExpandedWidthProperty =
        DependencyProperty.RegisterAttached(
            "DefaultExpandedWidth",
            typeof(double),
            typeof(CollapsibleGridColumnBehavior),
            new PropertyMetadata(248.0, OnColumnPropertyChanged));

    /// <summary>Gets the default expanded width for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <returns>Default expanded width in pixels.</returns>
    public static double GetDefaultExpandedWidth(DependencyObject obj) => (double)obj.GetValue(DefaultExpandedWidthProperty);

    /// <summary>Sets the default expanded width for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <param name="value">Default expanded width in pixels.</param>
    public static void SetDefaultExpandedWidth(DependencyObject obj, double value) => obj.SetValue(DefaultExpandedWidthProperty, value);

    /// <summary>
    /// Minimum allowed pixel width while expanded (also enforced during <see cref="GridSplitter"/> drag completion).
    /// </summary>
    public static readonly DependencyProperty MinExpandedWidthProperty =
        DependencyProperty.RegisterAttached(
            "MinExpandedWidth",
            typeof(double),
            typeof(CollapsibleGridColumnBehavior),
            new PropertyMetadata(0.0, OnColumnPropertyChanged));

    /// <summary>Gets the minimum expanded width for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <returns>Minimum expanded width in pixels.</returns>
    public static double GetMinExpandedWidth(DependencyObject obj) => (double)obj.GetValue(MinExpandedWidthProperty);

    /// <summary>Sets the minimum expanded width for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <param name="value">Minimum expanded width in pixels.</param>
    public static void SetMinExpandedWidth(DependencyObject obj, double value) => obj.SetValue(MinExpandedWidthProperty, value);

    /// <summary>
    /// Maximum allowed pixel width while expanded (also enforced during <see cref="GridSplitter"/> drag completion).
    /// </summary>
    public static readonly DependencyProperty MaxExpandedWidthProperty =
        DependencyProperty.RegisterAttached(
            "MaxExpandedWidth",
            typeof(double),
            typeof(CollapsibleGridColumnBehavior),
            new PropertyMetadata(double.PositiveInfinity, OnColumnPropertyChanged));

    /// <summary>Gets the maximum expanded width for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <returns>Maximum expanded width in pixels.</returns>
    public static double GetMaxExpandedWidth(DependencyObject obj) => (double)obj.GetValue(MaxExpandedWidthProperty);

    /// <summary>Sets the maximum expanded width for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <param name="value">Maximum expanded width in pixels.</param>
    public static void SetMaxExpandedWidth(DependencyObject obj, double value) => obj.SetValue(MaxExpandedWidthProperty, value);

    /// <summary>
    /// Optional companion flexible column kept at <c>1*</c> whenever this column resizes or collapses.
    /// </summary>
    public static readonly DependencyProperty StarCompanionColumnProperty =
        DependencyProperty.RegisterAttached(
            "StarCompanionColumn",
            typeof(ColumnDefinition),
            typeof(CollapsibleGridColumnBehavior),
            new PropertyMetadata(null, OnColumnPropertyChanged));

    /// <summary>Gets the paired flexible (<c>1*</c>) companion column for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <returns>The paired companion <see cref="ColumnDefinition"/>, or <c>null</c>.</returns>
    public static ColumnDefinition? GetStarCompanionColumn(DependencyObject obj) => (ColumnDefinition?)obj.GetValue(StarCompanionColumnProperty);

    /// <summary>Sets the paired flexible (<c>1*</c>) companion column for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ColumnDefinition"/>.</param>
    /// <param name="value">Companion column to keep sized to <c>1*</c>.</param>
    public static void SetStarCompanionColumn(DependencyObject obj, ColumnDefinition? value) => obj.SetValue(StarCompanionColumnProperty, value);

    /// <summary>
    /// Attached property placed on a <see cref="GridSplitter"/> pointing to the <see cref="ColumnDefinition"/>
    /// whose expanded width should be clamped and saved when the user completes a drag resize.
    /// </summary>
    public static readonly DependencyProperty SplitterTargetColumnProperty =
        DependencyProperty.RegisterAttached(
            "SplitterTargetColumn",
            typeof(ColumnDefinition),
            typeof(CollapsibleGridColumnBehavior),
            new PropertyMetadata(null, OnSplitterTargetColumnChanged));

    /// <summary>Gets the target <see cref="ColumnDefinition"/> controlled by the <paramref name="obj"/> splitter.</summary>
    /// <param name="obj">Target <see cref="GridSplitter"/>.</param>
    /// <returns>Target <see cref="ColumnDefinition"/>, or <c>null</c>.</returns>
    public static ColumnDefinition? GetSplitterTargetColumn(DependencyObject obj) => (ColumnDefinition?)obj.GetValue(SplitterTargetColumnProperty);

    /// <summary>Sets the target <see cref="ColumnDefinition"/> controlled by the <paramref name="obj"/> splitter.</summary>
    /// <param name="obj">Target <see cref="GridSplitter"/>.</param>
    /// <param name="value">Target <see cref="ColumnDefinition"/> to clamp and save on drag completion.</param>
    public static void SetSplitterTargetColumn(DependencyObject obj, ColumnDefinition? value) => obj.SetValue(SplitterTargetColumnProperty, value);

    /// <summary>
    /// Recomputes column width and min/max constraints whenever any sizing property or expanded state changes.
    /// </summary>
    /// <param name="d">Target <see cref="ColumnDefinition"/>.</param>
    /// <param name="e">Dependency property change arguments.</param>
    private static void OnColumnPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColumnDefinition column)
            ApplyColumnState(column);
    }

    /// <summary>
    /// Applies collapsed or expanded pixel dimensions and updates the companion <c>1*</c> column.
    /// </summary>
    /// <param name="column">The <see cref="ColumnDefinition"/> to update.</param>
    private static void ApplyColumnState(ColumnDefinition column)
    {
        if (GetIsExpanded(column) is not bool isExpanded)
            return;

        if (GetStarCompanionColumn(column) is ColumnDefinition companion)
            companion.Width = new GridLength(1, GridUnitType.Star);

        double collapsedWidth = Math.Max(0.0, GetCollapsedWidth(column));
        double minExpanded = Math.Max(0.0, GetMinExpandedWidth(column));
        double maxExpanded = Math.Max(minExpanded, GetMaxExpandedWidth(column));
        bool? previousExpanded = (bool?)column.GetValue(LastIsExpandedProperty);

        if (!isExpanded)
        {
            // Snapshot ActualWidth only when transitioning out of an expanded state.
            double captureThreshold = minExpanded > 0.0 ? minExpanded : 1.0;
            if (previousExpanded == true && column.ActualWidth >= captureThreshold)
                column.SetValue(SavedWidthProperty, column.ActualWidth);

            column.MinWidth = collapsedWidth;
            column.MaxWidth = collapsedWidth;
            column.Width = new GridLength(collapsedWidth, GridUnitType.Pixel);
            column.SetValue(LastIsExpandedProperty, false);
            return;
        }

        double savedWidth = (double)column.GetValue(SavedWidthProperty);
        double preferredWidth = double.IsNaN(savedWidth) ? GetDefaultExpandedWidth(column) : savedWidth;
        double clampedWidth = double.IsInfinity(maxExpanded)
            ? Math.Max(minExpanded, preferredWidth)
            : Math.Clamp(preferredWidth, minExpanded, maxExpanded);

        column.MinWidth = minExpanded;
        column.MaxWidth = maxExpanded;
        column.Width = new GridLength(clampedWidth, GridUnitType.Pixel);
        column.SetValue(LastIsExpandedProperty, true);
    }

    /// <summary>
    /// Subscribes to <see cref="Thumb.DragCompleted"/> and <c>Loaded</c>/<c>Unloaded</c> on a paired <see cref="GridSplitter"/>.
    /// </summary>
    /// <param name="d">Target <see cref="GridSplitter"/>.</param>
    /// <param name="e">Property change event data.</param>
    private static void OnSplitterTargetColumnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not GridSplitter splitter)
            return;

        if (e.NewValue is not null)
            HookSplitter(splitter);
        else
            UnhookSplitter(splitter);
    }

    /// <summary>Attaches splitter drag and lifecycle events idempotently.</summary>
    /// <param name="splitter">Target <see cref="GridSplitter"/>.</param>
    private static void HookSplitter(GridSplitter splitter)
    {
        if ((bool)splitter.GetValue(IsSplitterHookedProperty))
            return;

        splitter.SetValue(IsSplitterHookedProperty, true);
        splitter.DragCompleted += OnSplitterDragCompleted;
        splitter.Unloaded += OnSplitterUnloaded;
        splitter.Loaded += OnSplitterLoaded;
    }

    /// <summary>Detaches splitter drag and lifecycle events cleanly.</summary>
    /// <param name="splitter">Target <see cref="GridSplitter"/>.</param>
    private static void UnhookSplitter(GridSplitter splitter)
    {
        if (!(bool)splitter.GetValue(IsSplitterHookedProperty))
            return;

        splitter.SetValue(IsSplitterHookedProperty, false);
        splitter.DragCompleted -= OnSplitterDragCompleted;
        splitter.Unloaded -= OnSplitterUnloaded;
        splitter.Loaded -= OnSplitterLoaded;
    }

    /// <summary>Re-hooks drag completion if a cached splitter re-enters the visual tree.</summary>
    /// <param name="sender">The <see cref="GridSplitter"/>.</param>
    /// <param name="e">Routed event data.</param>
    private static void OnSplitterLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is GridSplitter splitter && GetSplitterTargetColumn(splitter) is not null)
        {
            splitter.DragCompleted -= OnSplitterDragCompleted;
            splitter.DragCompleted += OnSplitterDragCompleted;
        }
    }

    /// <summary>Unsubscribes <c>DragCompleted</c> when the splitter leaves the visual tree.</summary>
    /// <param name="sender">The <see cref="GridSplitter"/>.</param>
    /// <param name="e">Routed event data.</param>
    private static void OnSplitterUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is GridSplitter splitter)
            splitter.DragCompleted -= OnSplitterDragCompleted;
    }

    /// <summary>
    /// Clamps and saves the target column's width after the user finishes dragging the <see cref="GridSplitter"/>.
    /// </summary>
    /// <param name="sender">The dragged <see cref="GridSplitter"/>.</param>
    /// <param name="e">Drag completion event arguments.</param>
    private static void OnSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (sender is not GridSplitter splitter)
            return;

        if (GetSplitterTargetColumn(splitter) is not ColumnDefinition target || GetIsExpanded(target) != true)
            return;

        double minExpanded = Math.Max(0.0, GetMinExpandedWidth(target));
        double maxExpanded = Math.Max(minExpanded, GetMaxExpandedWidth(target));
        double clamped = double.IsInfinity(maxExpanded)
            ? Math.Max(minExpanded, target.ActualWidth)
            : Math.Clamp(target.ActualWidth, minExpanded, maxExpanded);

        target.SetValue(SavedWidthProperty, clamped);
        target.Width = new GridLength(clamped, GridUnitType.Pixel);

        if (GetStarCompanionColumn(target) is ColumnDefinition companion)
            companion.Width = new GridLength(1, GridUnitType.Star);
    }
}
