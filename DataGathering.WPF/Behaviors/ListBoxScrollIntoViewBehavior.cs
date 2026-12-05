// ============================================================================
// File: ListBoxScrollIntoViewBehavior.cs
// What it is: A WPF Attached Behavior for ListBox controls that smoothly scrolls
//             a bound item into view on DispatcherPriority.Background whenever a
//             ViewModel request counter increments.
// Analogy: Like an usher walking you to your reserved theater seat when you
//          tap "Find My Seat" (Locate), without the backstage coordinator
//          needing any direct handle to the theater seats (ListBox).
// Who uses it: EnOceanSendersView.xaml attaches it to SendersListBox.
// C# keywords:
//   - DispatcherPriority.Background : Runs after WPF finishes measuring newly
//     visible or re-sorted virtualized ListBox containers.
// ============================================================================

using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DataGathering.WPF.Behaviors;

/// <summary>
/// Attached behavior that scrolls <see cref="TargetItemProperty"/> into view inside a
/// <see cref="ListBox"/> whenever <see cref="RequestVersionProperty"/> increments.
/// </summary>
/// <remarks>
/// Using an incrementing version counter lets repeated clicks on Locate for the same item
/// trigger scrolling cleanly even when <see cref="TargetItemProperty"/> stays the same reference.
/// </remarks>
public static class ListBoxScrollIntoViewBehavior
{
    /// <summary>
    /// Attached property bound to the data item to bring into the ListBox viewport.
    /// </summary>
    public static readonly DependencyProperty TargetItemProperty =
        DependencyProperty.RegisterAttached(
            "TargetItem",
            typeof(object),
            typeof(ListBoxScrollIntoViewBehavior),
            new PropertyMetadata(null));

    /// <summary>Gets the target item to scroll into view from <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ListBox"/>.</param>
    /// <returns>The item object, or <c>null</c>.</returns>
    public static object? GetTargetItem(DependencyObject obj) => obj.GetValue(TargetItemProperty);

    /// <summary>Sets the target item to scroll into view on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ListBox"/>.</param>
    /// <param name="value">Item instance present in <c>Items</c>.</param>
    public static void SetTargetItem(DependencyObject obj, object? value) => obj.SetValue(TargetItemProperty, value);

    /// <summary>
    /// Attached monotonically increasing request counter that triggers a deferred <see cref="ListBox.ScrollIntoView"/>.
    /// </summary>
    public static readonly DependencyProperty RequestVersionProperty =
        DependencyProperty.RegisterAttached(
            "RequestVersion",
            typeof(int),
            typeof(ListBoxScrollIntoViewBehavior),
            new PropertyMetadata(0, OnRequestVersionChanged));

    /// <summary>Gets the current <see cref="RequestVersionProperty"/> counter from <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ListBox"/>.</param>
    /// <returns>Current integer version counter.</returns>
    public static int GetRequestVersion(DependencyObject obj) => (int)obj.GetValue(RequestVersionProperty);

    /// <summary>Sets the <see cref="RequestVersionProperty"/> counter on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="ListBox"/>.</param>
    /// <param name="value">Incremented request counter.</param>
    public static void SetRequestVersion(DependencyObject obj, int value) => obj.SetValue(RequestVersionProperty, value);

    /// <summary>
    /// Schedules <see cref="ListBox.ScrollIntoView"/> at <see cref="DispatcherPriority.Background"/> when triggered.
    /// </summary>
    /// <param name="d">Target <see cref="ListBox"/>.</param>
    /// <param name="e">Old and new integer version values.</param>
    private static void OnRequestVersionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListBox listBox || !listBox.IsLoaded)
            return;

        int next = (int)e.NewValue;
        int prev = (int)e.OldValue;
        if (next <= 0 || next <= prev)
            return;

        object? target = GetTargetItem(listBox);
        if (target is null)
            return;

        // Wait until WPF finishes laying out newly visible tabs or re-sorted containers.
        listBox.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (listBox.IsLoaded && listBox.IsVisible && listBox.Items.Contains(target))
                listBox.ScrollIntoView(target);
        }));
    }
}

