// ============================================================================
// File: LazyChartHostBehavior.cs
// What it is: A WPF Attached Behavior that lazily instantiates, binds, mounts,
//             and disposes a native Direct3D chart control inside a Border only
//             while the view is loaded in the visual tree and IsActive is true.
// Analogy: Like a movie projector that is plugged in and turned on only while an
//          audience is sitting in the theater (view is Loaded and has data),
//          and completely unplugged and packed away the moment the room empties
//          so zero electricity (GPU VRAM / Win32 HWND handles) is wasted.
// Who uses it: ChartWorkspaceView.xaml and EnOceanChartView.xaml via XAML
//              attached properties, eliminating all code-behind chart wiring.
// C# keywords:
//   - public static class : Container for WPF attached DependencyProperties.
//   - IDisposable         : Standard .NET contract to release unmanaged GPU/HWND resources.
// ============================================================================

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace DataGathering.WPF.Behaviors;

/// <summary>
/// Attached behavior for a <see cref="Decorator"/> (typically a <see cref="Border"/>) that mounts a
/// <see cref="DataTemplate"/> child control only when the container is loaded, has a non-null
/// <see cref="FrameworkElement.DataContext"/>, and <see cref="IsActiveProperty"/> is <c>true</c>.
/// Unloads and calls <see cref="IDisposable.Dispose"/> immediately when inactive or removed from the visual tree.
/// </summary>
/// <remarks>
/// Designed for native Direct3D controls such as <c>D3DChartHost</c> so switching tabs or hiding
/// an empty chart never leaves hidden HWNDs or GPU render targets allocated in memory.
/// </remarks>
public static class LazyChartHostBehavior
{
    /// <summary>
    /// Internal flag ensuring lifecycle events (<c>Loaded</c>, <c>Unloaded</c>, <c>DataContextChanged</c>)
    /// are subscribed at most once per host container.
    /// </summary>
    private static readonly DependencyProperty IsHookedProperty =
        DependencyProperty.RegisterAttached(
            "IsHooked",
            typeof(bool),
            typeof(LazyChartHostBehavior),
            new PropertyMetadata(false));

    /// <summary>
    /// Internal slot holding the currently mounted child element so we can unbind and dispose it deterministically.
    /// </summary>
    private static readonly DependencyProperty MountedHostProperty =
        DependencyProperty.RegisterAttached(
            "MountedHost",
            typeof(UIElement),
            typeof(LazyChartHostBehavior),
            new PropertyMetadata(null));

    /// <summary>
    /// Internal slot tracking the previous <see cref="FrameworkElement.DataContext"/> reference to detect swaps cleanly.
    /// </summary>
    private static readonly DependencyProperty LastDataContextProperty =
        DependencyProperty.RegisterAttached(
            "LastDataContext",
            typeof(object),
            typeof(LazyChartHostBehavior),
            new PropertyMetadata(null));

    /// <summary>
    /// Public attached <see cref="DependencyProperty"/> controlling whether the templated chart host should be mounted.
    /// Bind this in XAML to a ViewModel boolean such as <c>ShowNativeChartHost</c>.
    /// </summary>
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.RegisterAttached(
            "IsActive",
            typeof(bool),
            typeof(LazyChartHostBehavior),
            new PropertyMetadata(false, OnBehaviorPropertyChanged));

    /// <summary>Gets the current <see cref="IsActiveProperty"/> value from <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DependencyObject"/> (typically a <see cref="Border"/>).</param>
    /// <returns><c>true</c> if the native chart host should be mounted when loaded; otherwise <c>false</c>.</returns>
    public static bool GetIsActive(DependencyObject obj) => (bool)obj.GetValue(IsActiveProperty);

    /// <summary>Sets the <see cref="IsActiveProperty"/> value on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DependencyObject"/>.</param>
    /// <param name="value">Whether the native chart host should be mounted.</param>
    public static void SetIsActive(DependencyObject obj, bool value) => obj.SetValue(IsActiveProperty, value);

    /// <summary>
    /// Public attached <see cref="DependencyProperty"/> supplying the XAML <see cref="DataTemplate"/>
    /// instantiated inside the target <see cref="Decorator"/> whenever <see cref="IsActiveProperty"/> is true.
    /// </summary>
    public static readonly DependencyProperty HostTemplateProperty =
        DependencyProperty.RegisterAttached(
            "HostTemplate",
            typeof(DataTemplate),
            typeof(LazyChartHostBehavior),
            new PropertyMetadata(null, OnBehaviorPropertyChanged));

    /// <summary>Gets the current <see cref="HostTemplateProperty"/> template from <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DependencyObject"/>.</param>
    /// <returns>The <see cref="DataTemplate"/> used to instantiate the child control, or <c>null</c>.</returns>
    public static DataTemplate? GetHostTemplate(DependencyObject obj) => (DataTemplate?)obj.GetValue(HostTemplateProperty);

    /// <summary>Sets the <see cref="HostTemplateProperty"/> template on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="DependencyObject"/>.</param>
    /// <param name="value">Template declaring the chart host control and its XAML bindings.</param>
    public static void SetHostTemplate(DependencyObject obj, DataTemplate? value) => obj.SetValue(HostTemplateProperty, value);

    /// <summary>
    /// Property-changed callback invoked when either <see cref="IsActiveProperty"/> or <see cref="HostTemplateProperty"/> changes.
    /// </summary>
    /// <param name="d">Container <see cref="Decorator"/> (e.g., <see cref="Border"/>).</param>
    /// <param name="e">Property change event data.</param>
    private static void OnBehaviorPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Decorator decorator)
            return;

        EnsureLifecycleHooks(decorator);
        SyncHost(decorator);
    }

    /// <summary>
    /// Subscribes once to <c>Loaded</c>, <c>Unloaded</c>, and <c>DataContextChanged</c> on <paramref name="decorator"/>.
    /// </summary>
    /// <param name="decorator">The container element hosting the lazy chart.</param>
    private static void EnsureLifecycleHooks(Decorator decorator)
    {
        if ((bool)decorator.GetValue(IsHookedProperty))
            return;

        decorator.SetValue(IsHookedProperty, true);
        decorator.SetValue(LastDataContextProperty, decorator.DataContext);
        decorator.Loaded += OnDecoratorLoaded;
        decorator.Unloaded += OnDecoratorUnloaded;
        decorator.DataContextChanged += OnDecoratorDataContextChanged;
    }

    /// <summary>
    /// Handles WPF <c>Loaded</c> so the host mounts immediately if <see cref="IsActiveProperty"/> is already true.
    /// </summary>
    /// <param name="sender">The <see cref="Decorator"/> entering the visual tree.</param>
    /// <param name="e">Routed event arguments.</param>
    private static void OnDecoratorLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Decorator decorator)
            SyncHost(decorator);
    }

    /// <summary>
    /// Handles WPF <c>Unloaded</c> by immediately tearing down and disposing the native child host.
    /// </summary>
    /// <param name="sender">The <see cref="Decorator"/> leaving the visual tree.</param>
    /// <param name="e">Routed event arguments.</param>
    private static void OnDecoratorUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is Decorator decorator)
            Unmount(decorator);
    }

    /// <summary>
    /// Handles <see cref="FrameworkElement.DataContextChanged"/> by unmounting any stale instance before syncing.
    /// </summary>
    /// <param name="sender">The <see cref="Decorator"/> whose DataContext changed.</param>
    /// <param name="e">Old and new DataContext details.</param>
    private static void OnDecoratorDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not Decorator decorator)
            return;

        object? previous = decorator.GetValue(LastDataContextProperty);
        if (!ReferenceEquals(previous, e.NewValue))
        {
            Unmount(decorator);
            decorator.SetValue(LastDataContextProperty, e.NewValue);
        }

        SyncHost(decorator);
    }

    /// <summary>
    /// Mounts or unmounts the templated chart child so it exists if and only if loaded, active, and bound.
    /// </summary>
    /// <param name="decorator">The container <see cref="Decorator"/>.</param>
    private static void SyncHost(Decorator decorator)
    {
        if (!decorator.IsLoaded ||
            !GetIsActive(decorator) ||
            decorator.DataContext is null ||
            GetHostTemplate(decorator) is not DataTemplate template)
        {
            Unmount(decorator);
            return;
        }

        // Skip work when a live instance is already mounted inside the container.
        if (decorator.GetValue(MountedHostProperty) is not null)
            return;

        // Materialize the visual declared in XAML DataTemplate and insert it into the Border.
        DependencyObject content = template.LoadContent();
        if (content is not UIElement element)
        {
            if (content is IDisposable nonVisualDisposable)
                nonVisualDisposable.Dispose();
            return;
        }

        decorator.SetValue(MountedHostProperty, element);
        decorator.Child = element;
        decorator.UpdateLayout();
    }

    /// <summary>
    /// Removes the mounted child from <paramref name="decorator"/>, clears its WPF bindings, and disposes native resources.
    /// </summary>
    /// <param name="decorator">The container <see cref="Decorator"/>.</param>
    private static void Unmount(Decorator decorator)
    {
        if (decorator.GetValue(MountedHostProperty) is not UIElement host)
            return;

        decorator.SetValue(MountedHostProperty, null);
        decorator.Child = null;
        // ClearAllBindings drops ViewModel -> Control bindings cleanly before Dispose releases Direct3D handles.
        BindingOperations.ClearAllBindings(host);

        if (host is IDisposable disposable)
            disposable.Dispose();
    }
}

