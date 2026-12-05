// App.xaml.cs: C# code-behind for the WPF Application class (paired with App.xaml).
// It locks the entire process and WPF UI thread to one optimal CPU CCD / L3 cache domain
// before any windows or Direct3D 11/WPF render threads are created, applies color themes,
// creates MainWindow, and cleanly releases OS timer/MMCSS handles on exit.
using DataGathering.Charts.Demo.Services;
using DataGathering.Charts.Demo.ViewModels;
using DataGathering.Charts.Performance;
using DataGathering.Charts.Themes;
using System.Windows;
using System.Windows.Media;

namespace DataGathering.Charts.Demo;

/// <summary>
/// Represents the running WPF application instance and composition root.
/// The <c>partial</c> keyword means this class is combined at compile time with the auto-generated
/// code from <c>App.xaml</c>. It inherits from <see cref="Application"/> to manage app lifecycle and resources.
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// Root demo ViewModel created at startup and disposed on application exit.
    /// </summary>
    private MainDemoViewModel? _mainViewModel;
    /// <summary>
    /// Gets the process-wide single-CCD and NVIDIA low-latency guard initialized at startup.
    /// Kept alive for the lifetime of the app so 1 ms OS timer resolution and MMCSS remain active
    /// until <see cref="OnExit"/> disposes it.
    /// </summary>
    public static UiCcdLatencyGuard? LatencyGuard { get; private set; }

    /// <summary>
    /// Tracks whether the light color theme is currently active (<c>true</c> = Light, <c>false</c> = Dark).
    /// <c>static</c> means there is one shared copy for the whole app, and <c>private set</c> lets only
    /// code inside <see cref="App"/> change it.
    /// </summary>
    public static bool IsLightTheme { get; private set; }

    /// <summary>
    /// Runs automatically when WPF starts the application.
    /// <c>protected override</c> replaces the base <see cref="Application.OnStartup"/> method to pin
    /// the process and UI thread to one CCD first, apply the initial dark theme, and open <see cref="MainWindow"/>.
    /// </summary>
    /// <param name="e">Startup arguments passed by Windows (such as command-line parameters).</param>
    protected override void OnStartup(StartupEventArgs e)
    {
        // Let the base WPF Application class perform its standard startup initialization first
        base.OnStartup(e);

        // Pin process CPU sets / CCD affinity, MMCSS ("Games"), 1ms timer, and disable EcoQoS BEFORE
        // creating MainWindow, wpfgfx render threads, or Direct3D 11 devices so every thread inherits one CCD.
        LatencyGuard = UiCcdLatencyGuard.InitializeForCurrentUiThread();

        // Apply the default dark theme (using a named argument "isLight: false" for clarity)
        ApplyTheme(isLight: false);

        // Build WPF services and the root MainDemoViewModel at the composition root.
        IDemoThemeService themeService = new WpfDemoThemeService();
        IDemoFileDialogService fileDialogService = new WpfDemoFileDialogService();
        _mainViewModel = new MainDemoViewModel(Dispatcher, themeService, fileDialogService, LatencyGuard);

        // Create the main application window with a pure parameterless constructor, bind DataContext, and show it.
        var window = new MainWindow
        {
            DataContext = _mainViewModel
        };
        MainWindow = window;
        window.Show();
    }

    /// <summary>
    /// Runs when the WPF application shuts down, disposing the ViewModel and releasing OS timer and MMCSS handles cleanly.
    /// </summary>
    /// <param name="e">Exit event arguments containing the process exit code.</param>
    protected override void OnExit(ExitEventArgs e)
    {
        // Stop background seeders and telemetry timers before releasing affinity guards.
        _mainViewModel?.Dispose();
        _mainViewModel = null;

        // Revert timeBeginPeriod(1) and MMCSS registration before terminating the process
        LatencyGuard?.Dispose();
        LatencyGuard = null;
        base.OnExit(e);
    }

    /// <summary>
    /// Switches the entire demo UI and GPU chart renderer between Light Mode and Dark Mode.
    /// Because XAML controls reference brushes via <c>{DynamicResource ...}</c>, updating the brushes
    /// in <see cref="Application.Resources"/> refreshes all visible UI elements immediately.
    /// </summary>
    /// <param name="isLight"><c>true</c> to apply the light color palette; <c>false</c> for dark mode.</param>
    public static void ApplyTheme(bool isLight)
    {
        // Save the active theme flag so other parts of the app can inspect it
        IsLightTheme = isLight;
        // "Current" is the running Application instance; "is null" safely checks if we're in a test/headless context
        var app = Current;
        if (app is null) return;

        // Ternary operator (condition ? A : B): sets WPF's built-in window/control theme mode
        app.ThemeMode = isLight ? ThemeMode.Light : ThemeMode.Dark;
        // Also update the chart library's shared Direct3D/Direct2D theme colors (grid, axes, text)
        RenderResource.Instance.ApplyTheme(isLight);

        // Grab the app-wide resource dictionary and replace every named brush with Light or Dark RGB colors
        var r = app.Resources;
        if (isLight)
        {
            // Light palette: soft cool-gray canvas, white cards, dark slate text, sky-blue accent
            SetBrush(r, "SurfaceCanvasBrush", 0xF4, 0xF6, 0xFA);
            SetBrush(r, "SurfaceCardBrush", 0xFF, 0xFF, 0xFF);
            SetBrush(r, "SurfaceElevatedBrush", 0xEE, 0xF2, 0xF8);
            SetBrush(r, "BorderSubtleBrush", 0xDA, 0xE0, 0xEA);
            SetBrush(r, "TextPrimaryBrush", 0x11, 0x18, 0x27);
            SetBrush(r, "TextMutedBrush", 0x5B, 0x65, 0x77);
            SetBrush(r, "AccentBrush", 0x02, 0x84, 0xC7);
            SetBrush(r, "AccentSoftBrush", 0xE0, 0xF2, 0xFE);
            SetBrush(r, "SuccessBrush", 0x05, 0x96, 0x69);
            SetBrush(r, "WarningBrush", 0xD9, 0x77, 0x06);
            SetBrush(r, "DangerBrush", 0xDC, 0x26, 0x26);
        }
        else
        {
            // Dark palette: deep navy-charcoal surfaces, crisp light text, bright cyan accent
            SetBrush(r, "SurfaceCanvasBrush", 0x0D, 0x10, 0x17);
            SetBrush(r, "SurfaceCardBrush", 0x14, 0x18, 0x22);
            SetBrush(r, "SurfaceElevatedBrush", 0x1B, 0x21, 0x2F);
            SetBrush(r, "BorderSubtleBrush", 0x26, 0x2E, 0x40);
            SetBrush(r, "TextPrimaryBrush", 0xF3, 0xF5, 0xFA);
            SetBrush(r, "TextMutedBrush", 0x8B, 0x95, 0xA8);
            SetBrush(r, "AccentBrush", 0x38, 0xBD, 0xF8);
            SetBrush(r, "AccentSoftBrush", 0x16, 0x2E, 0x45);
            SetBrush(r, "SuccessBrush", 0x34, 0xD3, 0x99);
            SetBrush(r, "WarningBrush", 0xFB, 0xBF, 0x24);
            SetBrush(r, "DangerBrush", 0xF8, 0x71, 0x71);
        }
    }

    /// <summary>
    /// Helper method that creates a frozen <see cref="SolidColorBrush"/> from RGB bytes and stores it
    /// in the given <see cref="ResourceDictionary"/> under <paramref name="key"/>.
    /// </summary>
    /// <param name="resources">Target WPF resource dictionary to update.</param>
    /// <param name="key">Resource name referenced by XAML <c>{DynamicResource ...}</c>.</param>
    /// <param name="r">Red channel (0-255, written in hex like <c>0x0D</c>).</param>
    /// <param name="g">Green channel (0-255).</param>
    /// <param name="b">Blue channel (0-255).</param>
    private static void SetBrush(ResourceDictionary resources, string key, byte r, byte g, byte b)
    {
        // Create the brush from 8-bit RGB values
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        // Freeze() marks the brush immutable so WPF can render it faster and share it across threads
        brush.Freeze();
        // Store or overwrite the resource key so DynamicResource bindings update automatically
        resources[key] = brush;
    }
}

