// ============================================================================
// File: CollapsibleGridRowBehavior.cs
// What it is: A WPF Attached Behavior for Grid RowDefinitions and their paired
//             horizontal GridSplitters that collapses/expands bottom drawers
//             cleanly while remembering the user's preferred pixel height.
// Analogy: Like a pull-up window shade with stops: rolling it down hides it to
//          a slim 36px header bar, and opening it restores your chosen height.
// Who uses it: MainWindow.xaml (bottom BLE Telegram Inspector row + splitter).
// C# keywords:
//   - DependencyProperty.RegisterAttached : Extends RowDefinition and GridSplitter
//     from XAML without requiring code-behind handlers in the Window.
// ============================================================================

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DataGathering.WPF.Behaviors;

/// <summary>
/// Attached behavior synchronizing a <see cref="RowDefinition"/> height, <c>MinHeight</c>,
/// and <c>MaxHeight</c> with a bound expanded flag, while preserving user drag heights from a
/// paired horizontal <see cref="GridSplitter"/>.
/// </summary>
/// <remarks>
/// Mirrors <see cref="CollapsibleGridColumnBehavior"/> for vertical grid drawers.
/// </remarks>
public static class CollapsibleGridRowBehavior
{
    /// <summary>Internal slot storing the user's preferred expanded height across collapse cycles.</summary>
    private static readonly DependencyProperty SavedHeightProperty =
        DependencyProperty.RegisterAttached(
            "SavedHeight",
            typeof(double),
            typeof(CollapsibleGridRowBehavior),
            new PropertyMetadata(double.NaN));

    /// <summary>Internal slot tracking the previous expanded state so collapse only snapshots real expanded heights.</summary>
    private static readonly DependencyProperty LastIsExpandedProperty =
        DependencyProperty.RegisterAttached(
            "LastIsExpanded",
            typeof(bool?),
            typeof(CollapsibleGridRowBehavior),
            new PropertyMetadata(null));

    /// <summary>Internal flag ensuring splitter events are wired at most once per <see cref="GridSplitter"/>.</summary>
    private static readonly DependencyProperty IsSplitterHookedProperty =
        DependencyProperty.RegisterAttached(
            "IsSplitterHooked",
            typeof(bool),
            typeof(CollapsibleGridRowBehavior),
            new PropertyMetadata(false));

    /// <summary>Public attached property bound to the drawer's expanded boolean state (<c>null</c> until first bind).</summary>
    public static readonly DependencyProperty IsExpandedProperty =
        DependencyProperty.RegisterAttached(
            "IsExpanded",
            typeof(bool?),
            typeof(CollapsibleGridRowBehavior),
            new PropertyMetadata(null, OnRowPropertyChanged));

    /// <summary>Gets whether <paramref name="obj"/> is currently expanded.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <returns><c>true</c> if expanded, <c>false</c> if collapsed, or <c>null</c> if unset.</returns>
    public static bool? GetIsExpanded(DependencyObject obj) => (bool?)obj.GetValue(IsExpandedProperty);

    /// <summary>Sets whether <paramref name="obj"/> is expanded.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <param name="value">New expanded state.</param>
    public static void SetIsExpanded(DependencyObject obj, bool? value) => obj.SetValue(IsExpandedProperty, value);

    /// <summary>Pixel height applied when <see cref="IsExpandedProperty"/> is <c>false</c>.</summary>
    public static readonly DependencyProperty CollapsedHeightProperty =
        DependencyProperty.RegisterAttached(
            "CollapsedHeight",
            typeof(double),
            typeof(CollapsibleGridRowBehavior),
            new PropertyMetadata(0.0, OnRowPropertyChanged));

    /// <summary>Gets the collapsed pixel height for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <returns>Height in pixels when collapsed.</returns>
    public static double GetCollapsedHeight(DependencyObject obj) => (double)obj.GetValue(CollapsedHeightProperty);

    /// <summary>Sets the collapsed pixel height for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <param name="value">Height in pixels when collapsed.</param>
    public static void SetCollapsedHeight(DependencyObject obj, double value) => obj.SetValue(CollapsedHeightProperty, value);

    /// <summary>Default expanded height used before any splitter drag resize occurs.</summary>
    public static readonly DependencyProperty DefaultExpandedHeightProperty =
        DependencyProperty.RegisterAttached(
            "DefaultExpandedHeight",
            typeof(double),
            typeof(CollapsibleGridRowBehavior),
            new PropertyMetadata(190.0, OnRowPropertyChanged));

    /// <summary>Gets the default expanded height for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <returns>Default expanded height in pixels.</returns>
    public static double GetDefaultExpandedHeight(DependencyObject obj) => (double)obj.GetValue(DefaultExpandedHeightProperty);

    /// <summary>Sets the default expanded height for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <param name="value">Default expanded height in pixels.</param>
    public static void SetDefaultExpandedHeight(DependencyObject obj, double value) => obj.SetValue(DefaultExpandedHeightProperty, value);

    /// <summary>Minimum allowed height while expanded (also enforced when dragging the splitter).</summary>
    public static readonly DependencyProperty MinExpandedHeightProperty =
        DependencyProperty.RegisterAttached(
            "MinExpandedHeight",
            typeof(double),
            typeof(CollapsibleGridRowBehavior),
            new PropertyMetadata(100.0, OnRowPropertyChanged));

    /// <summary>Gets the minimum expanded height for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <returns>Minimum expanded height in pixels.</returns>
    public static double GetMinExpandedHeight(DependencyObject obj) => (double)obj.GetValue(MinExpandedHeightProperty);

    /// <summary>Sets the minimum expanded height for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <param name="value">Minimum expanded height in pixels.</param>
    public static void SetMinExpandedHeight(DependencyObject obj, double value) => obj.SetValue(MinExpandedHeightProperty, value);

    /// <summary>
    /// Minimum height restored when expanding from collapsed state (defaults to <c>120</c> so the table remains readable).
    /// </summary>
    public static readonly DependencyProperty MinRestoreHeightProperty =
        DependencyProperty.RegisterAttached(
            "MinRestoreHeight",
            typeof(double),
            typeof(CollapsibleGridRowBehavior),
            new PropertyMetadata(120.0, OnRowPropertyChanged));

    /// <summary>Gets the minimum restore height when re-expanding <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <returns>Minimum restore height in pixels.</returns>
    public static double GetMinRestoreHeight(DependencyObject obj) => (double)obj.GetValue(MinRestoreHeightProperty);

    /// <summary>Sets the minimum restore height when re-expanding <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <param name="value">Minimum restore height in pixels.</param>
    public static void SetMinRestoreHeight(DependencyObject obj, double value) => obj.SetValue(MinRestoreHeightProperty, value);

    /// <summary>Maximum allowed height while expanded.</summary>
    public static readonly DependencyProperty MaxExpandedHeightProperty =
        DependencyProperty.RegisterAttached(
            "MaxExpandedHeight",
            typeof(double),
            typeof(CollapsibleGridRowBehavior),
            new PropertyMetadata(double.PositiveInfinity, OnRowPropertyChanged));

    /// <summary>Gets the maximum expanded height for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <returns>Maximum expanded height in pixels.</returns>
    public static double GetMaxExpandedHeight(DependencyObject obj) => (double)obj.GetValue(MaxExpandedHeightProperty);

    /// <summary>Sets the maximum expanded height for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <param name="value">Maximum expanded height in pixels.</param>
    public static void SetMaxExpandedHeight(DependencyObject obj, double value) => obj.SetValue(MaxExpandedHeightProperty, value);

    /// <summary>Optional companion row kept at <c>1*</c> whenever this drawer resizes or toggles.</summary>
    public static readonly DependencyProperty StarCompanionRowProperty =
        DependencyProperty.RegisterAttached(
            "StarCompanionRow",
            typeof(RowDefinition),
            typeof(CollapsibleGridRowBehavior),
            new PropertyMetadata(null, OnRowPropertyChanged));

    /// <summary>Gets the paired flexible (<c>1*</c>) companion row for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <returns>The paired companion <see cref="RowDefinition"/>, or <c>null</c>.</returns>
    public static RowDefinition? GetStarCompanionRow(DependencyObject obj) => (RowDefinition?)obj.GetValue(StarCompanionRowProperty);

    /// <summary>Sets the paired flexible (<c>1*</c>) companion row for <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="RowDefinition"/>.</param>
    /// <param name="value">Companion row kept sized to <c>1*</c>.</param>
    public static void SetStarCompanionRow(DependencyObject obj, RowDefinition? value) => obj.SetValue(StarCompanionRowProperty, value);

    /// <summary>
    /// Attached property on a horizontal <see cref="GridSplitter"/> pointing to the <see cref="RowDefinition"/>
    /// whose height should be clamped and saved after dragging finishes.
    /// </summary>
    public static readonly DependencyProperty SplitterTargetRowProperty =
        DependencyProperty.RegisterAttached(
            "SplitterTargetRow",
            typeof(RowDefinition),
            typeof(CollapsibleGridRowBehavior),
            new PropertyMetadata(null, OnSplitterTargetRowChanged));

    /// <summary>Gets the target <see cref="RowDefinition"/> controlled by <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="GridSplitter"/>.</param>
    /// <returns>Target <see cref="RowDefinition"/>, or <c>null</c>.</returns>
    public static RowDefinition? GetSplitterTargetRow(DependencyObject obj) => (RowDefinition?)obj.GetValue(SplitterTargetRowProperty);

    /// <summary>Sets the target <see cref="RowDefinition"/> controlled by <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="GridSplitter"/>.</param>
    /// <param name="value">Target <see cref="RowDefinition"/> to clamp and persist.</param>
    public static void SetSplitterTargetRow(DependencyObject obj, RowDefinition? value) => obj.SetValue(SplitterTargetRowProperty, value);

    /// <summary>Updates row height and min/max bounds whenever a sizing or state property changes.</summary>
    /// <param name="d">Target <see cref="RowDefinition"/>.</param>
    /// <param name="e">Property change event data.</param>
    private static void OnRowPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RowDefinition row)
            ApplyRowState(row);
    }

    /// <summary>Applies collapsed or expanded pixel heights and resets the companion row to <c>1*</c>.</summary>
    /// <param name="row">Target <see cref="RowDefinition"/>.</param>
    private static void ApplyRowState(RowDefinition row)
    {
        if (GetIsExpanded(row) is not bool isExpanded)
            return;

        if (GetStarCompanionRow(row) is RowDefinition companion)
            companion.Height = new GridLength(1, GridUnitType.Star);

        double collapsedHeight = Math.Max(0.0, GetCollapsedHeight(row));
        double minExpanded = Math.Max(0.0, GetMinExpandedHeight(row));
        double maxExpanded = Math.Max(minExpanded, GetMaxExpandedHeight(row));
        double minRestore = Math.Clamp(GetMinRestoreHeight(row), minExpanded, maxExpanded);
        bool? previousExpanded = (bool?)row.GetValue(LastIsExpandedProperty);

        if (!isExpanded)
        {
            double captureThreshold = minExpanded > 0.0 ? minExpanded : 1.0;
            if (previousExpanded == true && row.ActualHeight >= captureThreshold)
                row.SetValue(SavedHeightProperty, row.ActualHeight);

            row.MinHeight = collapsedHeight;
            row.MaxHeight = collapsedHeight;
            row.Height = new GridLength(collapsedHeight, GridUnitType.Pixel);
            row.SetValue(LastIsExpandedProperty, false);
            return;
        }

        double savedHeight = (double)row.GetValue(SavedHeightProperty);
        double preferredHeight = double.IsNaN(savedHeight) ? GetDefaultExpandedHeight(row) : savedHeight;
        double clampedHeight = double.IsInfinity(maxExpanded)
            ? Math.Max(minRestore, preferredHeight)
            : Math.Clamp(preferredHeight, minRestore, maxExpanded);

        row.MinHeight = minExpanded;
        row.MaxHeight = maxExpanded;
        row.Height = new GridLength(clampedHeight, GridUnitType.Pixel);
        row.SetValue(LastIsExpandedProperty, true);
    }

    /// <summary>Attaches or detaches splitter drag-completion handling when <see cref="SplitterTargetRowProperty"/> changes.</summary>
    /// <param name="d">Target <see cref="GridSplitter"/>.</param>
    /// <param name="e">Property change event data.</param>
    private static void OnSplitterTargetRowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not GridSplitter splitter)
            return;

        if (e.NewValue is not null)
            HookSplitter(splitter);
        else
            UnhookSplitter(splitter);
    }

    /// <summary>Subscribes splitter drag and lifecycle events idempotently.</summary>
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

    /// <summary>Unsubscribes splitter drag and lifecycle events cleanly.</summary>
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

    /// <summary>Re-hooks drag completion if the splitter reloads into the visual tree.</summary>
    /// <param name="sender">The <see cref="GridSplitter"/>.</param>
    /// <param name="e">Routed event data.</param>
    private static void OnSplitterLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is GridSplitter splitter && GetSplitterTargetRow(splitter) is not null)
        {
            splitter.DragCompleted -= OnSplitterDragCompleted;
            splitter.DragCompleted += OnSplitterDragCompleted;
        }
    }

    /// <summary>Detaches <c>DragCompleted</c> when the splitter unloads.</summary>
    /// <param name="sender">The <see cref="GridSplitter"/>.</param>
    /// <param name="e">Routed event data.</param>
    private static void OnSplitterUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is GridSplitter splitter)
            splitter.DragCompleted -= OnSplitterDragCompleted;
    }

    /// <summary>Clamps and remembers the target row's pixel height after drag resizing completes.</summary>
    /// <param name="sender">The dragged <see cref="GridSplitter"/>.</param>
    /// <param name="e">Drag completion event data.</param>
    private static void OnSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (sender is not GridSplitter splitter)
            return;

        if (GetSplitterTargetRow(splitter) is not RowDefinition target || GetIsExpanded(target) != true)
            return;

        double minExpanded = Math.Max(0.0, GetMinExpandedHeight(target));
        double maxExpanded = Math.Max(minExpanded, GetMaxExpandedHeight(target));
        double clamped = double.IsInfinity(maxExpanded)
            ? Math.Max(minExpanded, target.ActualHeight)
            : Math.Clamp(target.ActualHeight, minExpanded, maxExpanded);

        target.SetValue(SavedHeightProperty, clamped);
        target.Height = new GridLength(clamped, GridUnitType.Pixel);

        if (GetStarCompanionRow(target) is RowDefinition companion)
            companion.Height = new GridLength(1, GridUnitType.Star);
    }
}
