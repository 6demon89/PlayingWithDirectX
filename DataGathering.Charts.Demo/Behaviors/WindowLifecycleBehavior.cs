// ============================================================================
// File: WindowLifecycleBehavior.cs
// What it is: A WPF Attached Behavior for Window controls that executes bound
//             ICommands when the Window finishes loading (one-shot) or closes,
//             eliminating Loaded / Closed event handlers from Window code-behind.
// Analogy: Like a doorbell wired directly to a ViewModel command: when the
//          window opens onto the screen for the first time, it rings
//          InitializeCommand automatically with zero C# in MainWindow.xaml.cs.
// Who uses it: DataGathering.Charts.Demo/MainWindow.xaml.
// C# keywords:
//   - DependencyProperty.RegisterAttached : Lets XAML bind ICommands onto Window.
//   - ICommand.CanExecute / Execute       : Standard WPF command invocation check.
// ============================================================================

using System.Windows;
using System.Windows.Input;

namespace DataGathering.Charts.Demo.Behaviors;

/// <summary>
/// Attached behavior enabling declarative XAML command execution on <see cref="Window.Loaded"/> (once)
/// and <see cref="Window.Closed"/> without writing event handlers in <c>*.xaml.cs</c>.
/// </summary>
/// <remarks>
/// Designed for zero code-behind WPF windows while preserving exact one-shot startup semantics.
/// </remarks>
public static class WindowLifecycleBehavior
{
    /// <summary>Internal flag ensuring <see cref="Window.Loaded"/> is subscribed at most once per window.</summary>
    private static readonly DependencyProperty IsLoadedHookedProperty =
        DependencyProperty.RegisterAttached(
            "IsLoadedHooked",
            typeof(bool),
            typeof(WindowLifecycleBehavior),
            new PropertyMetadata(false));

    /// <summary>Internal flag ensuring <see cref="LoadedCommandProperty"/> runs only once per window lifetime.</summary>
    private static readonly DependencyProperty HasExecutedLoadedProperty =
        DependencyProperty.RegisterAttached(
            "HasExecutedLoaded",
            typeof(bool),
            typeof(WindowLifecycleBehavior),
            new PropertyMetadata(false));

    /// <summary>Internal flag ensuring <see cref="Window.Closed"/> is subscribed at most once per window.</summary>
    private static readonly DependencyProperty IsClosedHookedProperty =
        DependencyProperty.RegisterAttached(
            "IsClosedHooked",
            typeof(bool),
            typeof(WindowLifecycleBehavior),
            new PropertyMetadata(false));

    /// <summary>Command executed once when the target <see cref="Window"/> raises <see cref="FrameworkElement.Loaded"/>.</summary>
    public static readonly DependencyProperty LoadedCommandProperty =
        DependencyProperty.RegisterAttached(
            "LoadedCommand",
            typeof(ICommand),
            typeof(WindowLifecycleBehavior),
            new PropertyMetadata(null, OnLoadedCommandChanged));

    /// <summary>Gets the <see cref="LoadedCommandProperty"/> attached to <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="Window"/>.</param>
    /// <returns>The bound <see cref="ICommand"/>, or <c>null</c>.</returns>
    public static ICommand? GetLoadedCommand(DependencyObject obj) => (ICommand?)obj.GetValue(LoadedCommandProperty);

    /// <summary>Sets the <see cref="LoadedCommandProperty"/> on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="Window"/>.</param>
    /// <param name="value">Command executed when the window finishes loading.</param>
    public static void SetLoadedCommand(DependencyObject obj, ICommand? value) => obj.SetValue(LoadedCommandProperty, value);

    /// <summary>Command executed when the target <see cref="Window"/> raises <see cref="Window.Closed"/>.</summary>
    public static readonly DependencyProperty ClosedCommandProperty =
        DependencyProperty.RegisterAttached(
            "ClosedCommand",
            typeof(ICommand),
            typeof(WindowLifecycleBehavior),
            new PropertyMetadata(null, OnClosedCommandChanged));

    /// <summary>Gets the <see cref="ClosedCommandProperty"/> attached to <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="Window"/>.</param>
    /// <returns>The bound <see cref="ICommand"/>, or <c>null</c>.</returns>
    public static ICommand? GetClosedCommand(DependencyObject obj) => (ICommand?)obj.GetValue(ClosedCommandProperty);

    /// <summary>Sets the <see cref="ClosedCommandProperty"/> on <paramref name="obj"/>.</summary>
    /// <param name="obj">Target <see cref="Window"/>.</param>
    /// <param name="value">Command executed when the window closes.</param>
    public static void SetClosedCommand(DependencyObject obj, ICommand? value) => obj.SetValue(ClosedCommandProperty, value);

    /// <summary>Hooks <c>Loaded</c> when a <see cref="LoadedCommandProperty"/> is attached.</summary>
    /// <param name="d">Target <see cref="FrameworkElement"/>.</param>
    /// <param name="e">Property change event data.</param>
    private static void OnLoadedCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
            return;

        if (e.NewValue is ICommand && !(bool)element.GetValue(IsLoadedHookedProperty))
        {
            element.SetValue(IsLoadedHookedProperty, true);
            element.Loaded += OnElementLoaded;
        }
    }

    /// <summary>Hooks <c>Closed</c> when a <see cref="ClosedCommandProperty"/> is attached.</summary>
    /// <param name="d">Target <see cref="Window"/>.</param>
    /// <param name="e">Property change event data.</param>
    private static void OnClosedCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window)
            return;

        if (e.NewValue is ICommand && !(bool)window.GetValue(IsClosedHookedProperty))
        {
            window.SetValue(IsClosedHookedProperty, true);
            window.Closed += OnWindowClosed;
        }
    }

    /// <summary>Runs the bound <see cref="LoadedCommandProperty"/> once and unhooks the <c>Loaded</c> listener.</summary>
    /// <param name="sender">The loaded window or element.</param>
    /// <param name="e">Routed event data.</param>
    private static void OnElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element)
            return;

        element.Loaded -= OnElementLoaded;
        element.SetValue(IsLoadedHookedProperty, false);

        if ((bool)element.GetValue(HasExecutedLoadedProperty))
            return;

        element.SetValue(HasExecutedLoadedProperty, true);
        ICommand? command = GetLoadedCommand(element);
        if (command is not null && command.CanExecute(null))
            command.Execute(null);
    }

    /// <summary>Runs the bound <see cref="ClosedCommandProperty"/> when the window closes and cleans up handlers.</summary>
    /// <param name="sender">The closing window.</param>
    /// <param name="e">Event arguments.</param>
    private static void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not Window window)
            return;

        window.Closed -= OnWindowClosed;
        window.SetValue(IsClosedHookedProperty, false);

        ICommand? command = GetClosedCommand(window);
        if (command is not null && command.CanExecute(null))
            command.Execute(null);
    }
}

