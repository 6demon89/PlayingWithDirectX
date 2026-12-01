// ============================================================================
// File: PulseHighlightBehavior.cs
// Purpose: WPF Attached Behavior that triggers smooth UI animations from XAML
//          bindings without placing animation code-behind in every window or
//          user control. Provides four visual effects for the EnOcean UI:
//            1. Activity pulse flash when a sender transmits/receives a packet.
//            2. Expanding radar ring pulse around active sender indicators.
//            3. Double-blink "locate sender" highlight when clicking Locate.
//            4. Subtle fade + slide-in entrance transition for detail panels.
//          Designed to be safe when WPF virtualized lists recycle row containers.
// ============================================================================

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DataGathering.WPF.Behaviors;

/// <summary>
/// Attached animation behaviors for subtle EnOcean sender activity flashes, radar ring pulses,
/// locate-sender highlights, and detail-panel entrance transitions.
/// Safe for virtualized ListBox/ItemsControl containers.
/// C# syntax note: A WPF "Attached Behavior" uses a <c>public static class</c> with
/// <see cref="DependencyProperty.RegisterAttached"/> properties so any XAML element can attach
/// extra properties (e.g., <c>behaviors:PulseHighlightBehavior.ActivityPulseTrigger="..."</c>).
/// </summary>
public static class PulseHighlightBehavior
{
    /// <summary>
    /// Internal attached property storing the last <see cref="FrameworkElement.DataContext"/> seen
    /// on a UI element, so we can detect when a virtualized list container is recycled for a different item.
    /// </summary>
    private static readonly DependencyProperty LastBoundContextProperty =
        DependencyProperty.RegisterAttached(
            "LastBoundContext",
            typeof(object),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(null));

    /// <summary>
    /// Internal flag ensuring we only subscribe to <c>DataContextChanged</c> and <c>Unloaded</c> once per element.
    /// </summary>
    private static readonly DependencyProperty HookedContextResetProperty =
        DependencyProperty.RegisterAttached(
            "HookedContextReset",
            typeof(bool),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(false));

    /// <summary>
    /// Internal generation counter incremented whenever an activity pulse starts or resets,
    /// so stale <c>Completed</c> callbacks from cancelled animations ignore cleanup.
    /// </summary>
    private static readonly DependencyProperty ActivityGenerationProperty =
        DependencyProperty.RegisterAttached(
            "ActivityGeneration",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0));

    /// <summary>
    /// Internal generation counter for radar ring animations to ignore stale completion callbacks.
    /// </summary>
    private static readonly DependencyProperty RadarGenerationProperty =
        DependencyProperty.RegisterAttached(
            "RadarGeneration",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0));

    /// <summary>
    /// Internal generation counter for locate-pulse animations to prevent an older pulse's completion
    /// handler from resetting a newer locate pulse.
    /// </summary>
    private static readonly DependencyProperty LocateGenerationProperty =
        DependencyProperty.RegisterAttached(
            "LocateGeneration",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0));

    /// <summary>
    /// Internal flag indicating an activity flash animation is currently playing on this element,
    /// used to coalesce rapid packet bursts into one clean pulse.
    /// </summary>
    private static readonly DependencyProperty IsActivityAnimatingProperty =
        DependencyProperty.RegisterAttached(
            "IsActivityAnimating",
            typeof(bool),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(false));

    /// <summary>
    /// Internal flag indicating a radar ring pulse animation is currently running on this element.
    /// </summary>
    private static readonly DependencyProperty IsRadarAnimatingProperty =
        DependencyProperty.RegisterAttached(
            "IsRadarAnimating",
            typeof(bool),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(false));

    /// <summary>
    /// Public attached <see cref="DependencyProperty"/> bound in XAML to an incrementing integer counter.
    /// Each time the bound integer increases (while the DataContext stays the same), a brief opacity flash plays.
    /// </summary>
    public static readonly DependencyProperty ActivityPulseTriggerProperty =
        DependencyProperty.RegisterAttached(
            "ActivityPulseTrigger",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0, OnActivityPulseTriggerChanged));

    /// <summary>Gets the current <see cref="ActivityPulseTriggerProperty"/> integer value from <paramref name="obj"/> (required XAML attached-property getter).</summary>
    /// <param name="obj">The target WPF UI element.</param>
    /// <returns>The current trigger counter value.</returns>
    public static int GetActivityPulseTrigger(DependencyObject obj) => (int)obj.GetValue(ActivityPulseTriggerProperty);

    /// <summary>Sets the <see cref="ActivityPulseTriggerProperty"/> integer value on <paramref name="obj"/> (required XAML attached-property setter).</summary>
    /// <param name="obj">The target WPF UI element.</param>
    /// <param name="value">New trigger counter value.</param>
    public static void SetActivityPulseTrigger(DependencyObject obj, int value) => obj.SetValue(ActivityPulseTriggerProperty, value);

    /// <summary>
    /// Public attached <see cref="DependencyProperty"/> bound in XAML to trigger an expanding,
    /// fading radar-ring pulse animation when its integer counter increases.
    /// </summary>
    public static readonly DependencyProperty RadarRingPulseTriggerProperty =
        DependencyProperty.RegisterAttached(
            "RadarRingPulseTrigger",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0, OnRadarRingPulseTriggerChanged));

    /// <summary>Gets the current <see cref="RadarRingPulseTriggerProperty"/> integer value from <paramref name="obj"/>.</summary>
    /// <param name="obj">The target WPF UI element.</param>
    /// <returns>The current trigger counter value.</returns>
    public static int GetRadarRingPulseTrigger(DependencyObject obj) => (int)obj.GetValue(RadarRingPulseTriggerProperty);

    /// <summary>Sets the <see cref="RadarRingPulseTriggerProperty"/> integer value on <paramref name="obj"/>.</summary>
    /// <param name="obj">The target WPF UI element.</param>
    /// <param name="value">New trigger counter value.</param>
    public static void SetRadarRingPulseTrigger(DependencyObject obj, int value) => obj.SetValue(RadarRingPulseTriggerProperty, value);

    /// <summary>
    /// Public attached <see cref="DependencyProperty"/> bound in XAML to trigger a two-beat
    /// "locate" highlight flash when the user asks to highlight a selected sender.
    /// </summary>
    public static readonly DependencyProperty LocatePulseTriggerProperty =
        DependencyProperty.RegisterAttached(
            "LocatePulseTrigger",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0, OnLocatePulseTriggerChanged));

    /// <summary>Gets the current <see cref="LocatePulseTriggerProperty"/> integer value from <paramref name="obj"/>.</summary>
    /// <param name="obj">The target WPF UI element.</param>
    /// <returns>The current trigger counter value.</returns>
    public static int GetLocatePulseTrigger(DependencyObject obj) => (int)obj.GetValue(LocatePulseTriggerProperty);

    /// <summary>Sets the <see cref="LocatePulseTriggerProperty"/> integer value on <paramref name="obj"/>.</summary>
    /// <param name="obj">The target WPF UI element.</param>
    /// <param name="value">New trigger counter value.</param>
    public static void SetLocatePulseTrigger(DependencyObject obj, int value) => obj.SetValue(LocatePulseTriggerProperty, value);

    /// <summary>
    /// Public attached <see cref="DependencyProperty"/> bound in XAML to an object (such as the selected sender);
    /// whenever it changes to a non-null value, the element plays a subtle fade + horizontal slide entrance animation.
    /// </summary>
    public static readonly DependencyProperty EntranceTriggerProperty =
        DependencyProperty.RegisterAttached(
            "EntranceTrigger",
            typeof(object),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(null, OnEntranceTriggerChanged));

    /// <summary>Gets the current <see cref="EntranceTriggerProperty"/> value from <paramref name="obj"/>.</summary>
    /// <param name="obj">The target WPF UI element.</param>
    /// <returns>The current trigger object, or <c>null</c>.</returns>
    public static object? GetEntranceTrigger(DependencyObject obj) => obj.GetValue(EntranceTriggerProperty);

    /// <summary>Sets the <see cref="EntranceTriggerProperty"/> value on <paramref name="obj"/>.</summary>
    /// <param name="obj">The target WPF UI element.</param>
    /// <param name="value">Trigger object (changing to a non-null value starts the entrance transition).</param>
    public static void SetEntranceTrigger(DependencyObject obj, object? value) => obj.SetValue(EntranceTriggerProperty, value);

    /// <summary>
    /// Hooks <see cref="FrameworkElement.DataContextChanged"/> and <see cref="FrameworkElement.Unloaded"/>
    /// once per element so animations are cleanly stopped if the element leaves the screen or is recycled.
    /// </summary>
    /// <param name="fe">The WPF element being animated.</param>
    private static void EnsureContextResetHook(FrameworkElement fe)
    {
        // Guard clause: if we already attached event handlers to this element, do nothing.
        if ((bool)fe.GetValue(HookedContextResetProperty))
            return;

        // Mark hooked, record the current DataContext, and subscribe to lifecycle reset events.
        fe.SetValue(HookedContextResetProperty, true);
        fe.SetValue(LastBoundContextProperty, fe.DataContext);
        fe.DataContextChanged += OnElementDataContextChanged;
        fe.Unloaded += OnElementUnloaded;
    }

    /// <summary>
    /// Event handler invoked when a UI element's <see cref="FrameworkElement.DataContext"/> changes
    /// (for instance, when a virtualized ListBox reuses a row container for a different sensor).
    /// </summary>
    /// <param name="sender">The element whose DataContext changed.</param>
    /// <param name="e">Old and new DataContext details.</param>
    private static void OnElementDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Stop any in-progress flash/ring animation so the new item doesn't inherit the old item's pulse.
        // C# syntax note: "sender is FrameworkElement fe" checks the type and casts into "fe" in one step.
        if (sender is FrameworkElement fe)
            ResetElementAnimations(fe);
    }

    /// <summary>
    /// Event handler invoked when an animated element is unloaded from the visual tree.
    /// </summary>
    /// <param name="sender">The element being unloaded.</param>
    /// <param name="e">Routed event data.</param>
    private static void OnElementUnloaded(object sender, RoutedEventArgs e)
    {
        // Clear active animations and reset opacity/scale when the element is removed from view.
        if (sender is FrameworkElement fe)
            ResetElementAnimations(fe);
    }

    /// <summary>
    /// Immediately cancels any running opacity or scale animations on <paramref name="fe"/>,
    /// advances generation counters so stale completion callbacks become no-ops, and restores idle defaults.
    /// </summary>
    /// <param name="fe">The element to reset.</param>
    private static void ResetElementAnimations(FrameworkElement fe)
    {
        // Increment all generation counters so any in-flight Completed lambdas will see a mismatch and exit.
        fe.SetValue(ActivityGenerationProperty, (int)fe.GetValue(ActivityGenerationProperty) + 1);
        fe.SetValue(RadarGenerationProperty, (int)fe.GetValue(RadarGenerationProperty) + 1);
        fe.SetValue(LocateGenerationProperty, (int)fe.GetValue(LocateGenerationProperty) + 1);
        fe.SetValue(IsActivityAnimatingProperty, false);
        fe.SetValue(IsRadarAnimatingProperty, false);

        // Passing null to BeginAnimation detaches the active animation clock from Opacity, then set Opacity = 0.
        fe.BeginAnimation(UIElement.OpacityProperty, null);
        fe.Opacity = 0;

        // If the element uses a mutable ScaleTransform (for radar rings), detach its animations and reset scale to 1.0.
        if (fe.RenderTransform is ScaleTransform scale && !scale.IsFrozen)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
        }
    }

    /// <summary>
    /// Validates whether an integer trigger counter change should actually start an animation,
    /// filtering out initial bindings, unloaded elements, and virtualized container recycling.
    /// </summary>
    /// <param name="fe">Target UI element.</param>
    /// <param name="e">Property change arguments containing <c>OldValue</c> and <c>NewValue</c>.</param>
    /// <returns><c>true</c> if the counter genuinely incremented for the same loaded DataContext; otherwise <c>false</c>.</returns>
    private static bool ShouldAnimateOnVersionChange(FrameworkElement fe, DependencyPropertyChangedEventArgs e)
    {
        // Make sure container-recycle and unload cleanup hooks are registered.
        EnsureContextResetHook(fe);

        int next = (int)e.NewValue;
        int prev = (int)e.OldValue;

        // Check if DataContext is still the exact same object reference as before.
        object? lastContext = fe.GetValue(LastBoundContextProperty);
        object? currentContext = fe.DataContext;
        bool sameContext = ReferenceEquals(lastContext, currentContext);
        fe.SetValue(LastBoundContextProperty, currentContext);

        // If reset to <= 0, not yet loaded into UI, or recycled to a different DataContext, reset and skip animating.
        if (next <= 0 || !fe.IsLoaded || !sameContext)
        {
            ResetElementAnimations(fe);
            return false;
        }

        // Only animate when the trigger counter actually increased.
        return next > prev;
    }

    /// <summary>
    /// Property-changed callback for <see cref="ActivityPulseTriggerProperty"/>.
    /// Plays a 520 ms keyframe opacity pulse (0 -&gt; 0.34 -&gt; 0) when triggered.
    /// </summary>
    /// <param name="d">DependencyObject whose attached property changed.</param>
    /// <param name="e">Old and new integer trigger values.</param>
    private static void OnActivityPulseTriggerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Only FrameworkElements support IsLoaded, DataContext, and Opacity animations.
        // C# syntax note: "d is not FrameworkElement fe" is a negated pattern check with early return.
        if (d is not FrameworkElement fe)
            return;

        // Ignore initial load, resets, or virtualized container recycling.
        if (!ShouldAnimateOnVersionChange(fe, e))
            return;

        // Coalesce overlapping bursts so an active pulse always finishes back to Opacity = 0
        if ((bool)fe.GetValue(IsActivityAnimatingProperty))
            return;

        // Advance and capture the generation token for this animation run.
        int gen = (int)fe.GetValue(ActivityGenerationProperty) + 1;
        fe.SetValue(ActivityGenerationProperty, gen);
        fe.SetValue(IsActivityAnimatingProperty, true);

        // Build a keyframe animation that peaks at 34% opacity at 90 ms and fades smoothly back to 0% at 520 ms.
        // FillBehavior.Stop tells WPF not to hold a locked animation value after completion.
        var anim = new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop
        };
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.34, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(520)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));

        // When the animation ends naturally, clear the animation clock and mark IsActivityAnimating false
        // (only if no reset or newer generation superseded this run).
        anim.Completed += (_, _) =>
        {
            if ((int)fe.GetValue(ActivityGenerationProperty) != gen)
                return;

            fe.BeginAnimation(UIElement.OpacityProperty, null);
            fe.Opacity = 0;
            fe.SetValue(IsActivityAnimatingProperty, false);
        };

        // Start from transparent and apply the animation, replacing any previous clock cleanly.
        fe.Opacity = 0;
        fe.BeginAnimation(UIElement.OpacityProperty, anim, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Property-changed callback for <see cref="RadarRingPulseTriggerProperty"/>.
    /// Scales the element from 1.0x to 2.4x over 500 ms while fading opacity from 0.85 to 0.
    /// </summary>
    /// <param name="d">DependencyObject whose attached property changed.</param>
    /// <param name="e">Old and new integer trigger values.</param>
    private static void OnRadarRingPulseTriggerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Ensure target is a FrameworkElement and the trigger increment is valid for the current DataContext.
        if (d is not FrameworkElement fe)
            return;

        if (!ShouldAnimateOnVersionChange(fe, e))
            return;

        // Avoid restarting a radar ring mid-flight during rapid bursts.
        if ((bool)fe.GetValue(IsRadarAnimatingProperty))
            return;

        // Capture a fresh generation token and mark the radar animation active.
        int gen = (int)fe.GetValue(RadarGenerationProperty) + 1;
        fe.SetValue(RadarGenerationProperty, gen);
        fe.SetValue(IsRadarAnimatingProperty, true);

        // Center the transform origin at (0.5, 0.5) so the ring expands evenly outward from its middle.
        fe.RenderTransformOrigin = new Point(0.5, 0.5);
        if (fe.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform(1.0, 1.0);
            fe.RenderTransform = scale;
        }

        // Create smooth CubicEase-out scale animations from 1.0 -> 2.4 on both X and Y axes over 500 ms.
        var scaleXAnim = new DoubleAnimation(1.0, 2.4, TimeSpan.FromMilliseconds(500))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

        var scaleYAnim = new DoubleAnimation(1.0, 2.4, TimeSpan.FromMilliseconds(500))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

        // Fade opacity from 0.85 down to 0.0 over the same 500 ms duration.
        var opacityAnim = new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop
        };
        opacityAnim.KeyFrames.Add(new LinearDoubleKeyFrame(0.85, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        opacityAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(500)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));

        // Reset scale back to 1.0 and opacity back to 0 when finished (unless superseded by a newer generation).
        opacityAnim.Completed += (_, _) =>
        {
            if ((int)fe.GetValue(RadarGenerationProperty) != gen)
                return;

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            fe.BeginAnimation(UIElement.OpacityProperty, null);
            fe.Opacity = 0;
            fe.SetValue(IsRadarAnimatingProperty, false);
        };

        // Launch all three synchronized animations (ScaleX, ScaleY, and Opacity).
        fe.Opacity = 0;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnim, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnim, HandoffBehavior.SnapshotAndReplace);
        fe.BeginAnimation(UIElement.OpacityProperty, opacityAnim, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Property-changed callback for <see cref="LocatePulseTriggerProperty"/>.
    /// Plays a prominent double-flash opacity pulse (0 -&gt; 0.50 -&gt; 0.14 -&gt; 0.45 -&gt; 0) over 1080 ms
    /// so the user can easily spot a sender in the list.
    /// </summary>
    /// <param name="d">DependencyObject whose attached property changed.</param>
    /// <param name="e">Old and new integer trigger values.</param>
    private static void OnLocatePulseTriggerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Guard: must be a loaded FrameworkElement whose counter strictly increased.
        if (d is not FrameworkElement fe)
            return;

        EnsureContextResetHook(fe);
        int next = (int)e.NewValue;
        int prev = (int)e.OldValue;
        if (next <= 0 || next <= prev || !fe.IsLoaded)
            return;

        // Allow locate animation even right after selecting a sender
        fe.SetValue(LastBoundContextProperty, fe.DataContext);

        // Advance generation counter so an overlapping Locate click cleanly takes over.
        int gen = (int)fe.GetValue(LocateGenerationProperty) + 1;
        fe.SetValue(LocateGenerationProperty, gen);

        // Build a two-pulse keyframe opacity curve (double-blink) lasting 1.08 seconds total.
        var anim = new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop
        };
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.50, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.14, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(360)),
            new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.45, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(560)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1080)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));

        // Detach the animation clock and return opacity to 0 once complete (if still the active generation).
        anim.Completed += (_, _) =>
        {
            if ((int)fe.GetValue(LocateGenerationProperty) != gen)
                return;

            fe.BeginAnimation(UIElement.OpacityProperty, null);
            fe.Opacity = 0;
        };

        // Start the locate highlight pulse immediately.
        fe.Opacity = 0;
        fe.BeginAnimation(UIElement.OpacityProperty, anim, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Property-changed callback for <see cref="EntranceTriggerProperty"/>.
    /// Gently fades opacity from 0.65 to 1.0 while sliding 10 pixels left into place over 170 ms.
    /// </summary>
    /// <param name="d">DependencyObject whose attached property changed.</param>
    /// <param name="e">Old and new trigger object values.</param>
    private static void OnEntranceTriggerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Only animate loaded FrameworkElements when the new trigger value is non-null.
        if (d is not FrameworkElement fe || e.NewValue is null || !fe.IsLoaded)
            return;

        // Ensure the element has an unfrozen TranslateTransform we can slide along the X axis.
        if (fe.RenderTransform is not TranslateTransform translate || translate.IsFrozen)
        {
            translate = new TranslateTransform(0, 0);
            fe.RenderTransform = translate;
        }

        // Fade from 65% to 100% opacity over 170 ms.
        var fadeAnim = new DoubleAnimation(0.65, 1.0, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

        // Slide horizontally from +10 px offset back to 0 px over 170 ms.
        var slideAnim = new DoubleAnimation(10.0, 0.0, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

        // Run both fade and slide animations together using SnapshotAndReplace handoff.
        fe.BeginAnimation(UIElement.OpacityProperty, fadeAnim, HandoffBehavior.SnapshotAndReplace);
        translate.BeginAnimation(TranslateTransform.XProperty, slideAnim, HandoffBehavior.SnapshotAndReplace);
    }
}

