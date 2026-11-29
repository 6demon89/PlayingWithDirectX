using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DataGathering.WPF.Behaviors;

/// <summary>
/// Attached animation behaviors for subtle EnOcean sender activity flashes, radar ring pulses,
/// locate-sender highlights, and detail-panel entrance transitions.
/// Safe for virtualized ListBox/ItemsControl containers.
/// </summary>
public static class PulseHighlightBehavior
{
    private static readonly DependencyProperty LastBoundContextProperty =
        DependencyProperty.RegisterAttached(
            "LastBoundContext",
            typeof(object),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(null));

    private static readonly DependencyProperty HookedContextResetProperty =
        DependencyProperty.RegisterAttached(
            "HookedContextReset",
            typeof(bool),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(false));

    private static readonly DependencyProperty ActivityGenerationProperty =
        DependencyProperty.RegisterAttached(
            "ActivityGeneration",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0));

    private static readonly DependencyProperty RadarGenerationProperty =
        DependencyProperty.RegisterAttached(
            "RadarGeneration",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0));

    private static readonly DependencyProperty LocateGenerationProperty =
        DependencyProperty.RegisterAttached(
            "LocateGeneration",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0));

    private static readonly DependencyProperty IsActivityAnimatingProperty =
        DependencyProperty.RegisterAttached(
            "IsActivityAnimating",
            typeof(bool),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(false));

    private static readonly DependencyProperty IsRadarAnimatingProperty =
        DependencyProperty.RegisterAttached(
            "IsRadarAnimating",
            typeof(bool),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(false));

    public static readonly DependencyProperty ActivityPulseTriggerProperty =
        DependencyProperty.RegisterAttached(
            "ActivityPulseTrigger",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0, OnActivityPulseTriggerChanged));

    public static int GetActivityPulseTrigger(DependencyObject obj) => (int)obj.GetValue(ActivityPulseTriggerProperty);
    public static void SetActivityPulseTrigger(DependencyObject obj, int value) => obj.SetValue(ActivityPulseTriggerProperty, value);

    public static readonly DependencyProperty RadarRingPulseTriggerProperty =
        DependencyProperty.RegisterAttached(
            "RadarRingPulseTrigger",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0, OnRadarRingPulseTriggerChanged));

    public static int GetRadarRingPulseTrigger(DependencyObject obj) => (int)obj.GetValue(RadarRingPulseTriggerProperty);
    public static void SetRadarRingPulseTrigger(DependencyObject obj, int value) => obj.SetValue(RadarRingPulseTriggerProperty, value);

    public static readonly DependencyProperty LocatePulseTriggerProperty =
        DependencyProperty.RegisterAttached(
            "LocatePulseTrigger",
            typeof(int),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(0, OnLocatePulseTriggerChanged));

    public static int GetLocatePulseTrigger(DependencyObject obj) => (int)obj.GetValue(LocatePulseTriggerProperty);
    public static void SetLocatePulseTrigger(DependencyObject obj, int value) => obj.SetValue(LocatePulseTriggerProperty, value);

    public static readonly DependencyProperty EntranceTriggerProperty =
        DependencyProperty.RegisterAttached(
            "EntranceTrigger",
            typeof(object),
            typeof(PulseHighlightBehavior),
            new PropertyMetadata(null, OnEntranceTriggerChanged));

    public static object? GetEntranceTrigger(DependencyObject obj) => obj.GetValue(EntranceTriggerProperty);
    public static void SetEntranceTrigger(DependencyObject obj, object? value) => obj.SetValue(EntranceTriggerProperty, value);

    private static void EnsureContextResetHook(FrameworkElement fe)
    {
        if ((bool)fe.GetValue(HookedContextResetProperty))
            return;

        fe.SetValue(HookedContextResetProperty, true);
        fe.SetValue(LastBoundContextProperty, fe.DataContext);
        fe.DataContextChanged += OnElementDataContextChanged;
        fe.Unloaded += OnElementUnloaded;
    }

    private static void OnElementDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement fe)
            ResetElementAnimations(fe);
    }

    private static void OnElementUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
            ResetElementAnimations(fe);
    }

    private static void ResetElementAnimations(FrameworkElement fe)
    {
        fe.SetValue(ActivityGenerationProperty, (int)fe.GetValue(ActivityGenerationProperty) + 1);
        fe.SetValue(RadarGenerationProperty, (int)fe.GetValue(RadarGenerationProperty) + 1);
        fe.SetValue(LocateGenerationProperty, (int)fe.GetValue(LocateGenerationProperty) + 1);
        fe.SetValue(IsActivityAnimatingProperty, false);
        fe.SetValue(IsRadarAnimatingProperty, false);

        fe.BeginAnimation(UIElement.OpacityProperty, null);
        fe.Opacity = 0;

        if (fe.RenderTransform is ScaleTransform scale && !scale.IsFrozen)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
        }
    }

    private static bool ShouldAnimateOnVersionChange(FrameworkElement fe, DependencyPropertyChangedEventArgs e)
    {
        EnsureContextResetHook(fe);

        int next = (int)e.NewValue;
        int prev = (int)e.OldValue;

        object? lastContext = fe.GetValue(LastBoundContextProperty);
        object? currentContext = fe.DataContext;
        bool sameContext = ReferenceEquals(lastContext, currentContext);
        fe.SetValue(LastBoundContextProperty, currentContext);

        if (next <= 0 || !fe.IsLoaded || !sameContext)
        {
            ResetElementAnimations(fe);
            return false;
        }

        return next > prev;
    }

    private static void OnActivityPulseTriggerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe)
            return;

        if (!ShouldAnimateOnVersionChange(fe, e))
            return;

        // Coalesce overlapping bursts so an active pulse always finishes back to Opacity = 0
        if ((bool)fe.GetValue(IsActivityAnimatingProperty))
            return;

        int gen = (int)fe.GetValue(ActivityGenerationProperty) + 1;
        fe.SetValue(ActivityGenerationProperty, gen);
        fe.SetValue(IsActivityAnimatingProperty, true);

        var anim = new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop
        };
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.34, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(520)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));

        anim.Completed += (_, _) =>
        {
            if ((int)fe.GetValue(ActivityGenerationProperty) != gen)
                return;

            fe.BeginAnimation(UIElement.OpacityProperty, null);
            fe.Opacity = 0;
            fe.SetValue(IsActivityAnimatingProperty, false);
        };

        fe.Opacity = 0;
        fe.BeginAnimation(UIElement.OpacityProperty, anim, HandoffBehavior.SnapshotAndReplace);
    }

    private static void OnRadarRingPulseTriggerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe)
            return;

        if (!ShouldAnimateOnVersionChange(fe, e))
            return;

        if ((bool)fe.GetValue(IsRadarAnimatingProperty))
            return;

        int gen = (int)fe.GetValue(RadarGenerationProperty) + 1;
        fe.SetValue(RadarGenerationProperty, gen);
        fe.SetValue(IsRadarAnimatingProperty, true);

        fe.RenderTransformOrigin = new Point(0.5, 0.5);
        if (fe.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform(1.0, 1.0);
            fe.RenderTransform = scale;
        }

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

        var opacityAnim = new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop
        };
        opacityAnim.KeyFrames.Add(new LinearDoubleKeyFrame(0.85, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        opacityAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(500)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));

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

        fe.Opacity = 0;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnim, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnim, HandoffBehavior.SnapshotAndReplace);
        fe.BeginAnimation(UIElement.OpacityProperty, opacityAnim, HandoffBehavior.SnapshotAndReplace);
    }

    private static void OnLocatePulseTriggerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe)
            return;

        EnsureContextResetHook(fe);
        int next = (int)e.NewValue;
        int prev = (int)e.OldValue;
        if (next <= 0 || next <= prev || !fe.IsLoaded)
            return;

        // Allow locate animation even right after selecting a sender
        fe.SetValue(LastBoundContextProperty, fe.DataContext);

        int gen = (int)fe.GetValue(LocateGenerationProperty) + 1;
        fe.SetValue(LocateGenerationProperty, gen);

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

        anim.Completed += (_, _) =>
        {
            if ((int)fe.GetValue(LocateGenerationProperty) != gen)
                return;

            fe.BeginAnimation(UIElement.OpacityProperty, null);
            fe.Opacity = 0;
        };

        fe.Opacity = 0;
        fe.BeginAnimation(UIElement.OpacityProperty, anim, HandoffBehavior.SnapshotAndReplace);
    }

    private static void OnEntranceTriggerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe || e.NewValue is null || !fe.IsLoaded)
            return;

        if (fe.RenderTransform is not TranslateTransform translate || translate.IsFrozen)
        {
            translate = new TranslateTransform(0, 0);
            fe.RenderTransform = translate;
        }

        var fadeAnim = new DoubleAnimation(0.65, 1.0, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

        var slideAnim = new DoubleAnimation(10.0, 0.0, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

        fe.BeginAnimation(UIElement.OpacityProperty, fadeAnim, HandoffBehavior.SnapshotAndReplace);
        translate.BeginAnimation(TranslateTransform.XProperty, slideAnim, HandoffBehavior.SnapshotAndReplace);
    }
}

