// =============================================================================
// File: ThemePaletteManager.cs
// Layer: WPF Services (Dynamic Light/Dark Theme Palette Manager)
// Purpose:
//   Defines the ThemePaletteManager static class, which detects the Windows app
//   theme (or user override via AppThemePreference) and updates WPF's
//   Application.Resources SolidColorBrush entries plus the GPU Vortice
//   Direct3D11 chart RenderResource palette in real time.
// C# keywords used:
//   - "public static class": holds application-wide theme state and methods
//     without creating instances with "new".
//   - "private set": external callers can read a property, while only this class
//     can update it.
//   - "event Action<bool>?": nullable callback event notifying listeners when
//     Light (true) or Dark (false) theme brushes have been applied.
// =============================================================================

using DataGathering.Charts.Themes;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;

namespace DataGathering.WPF.Services;

/// <summary>
/// Synchronizes custom engineering typography, semantic status banners, cards, KPI accents,
/// RX/TX badges, and Vortice D3D11 chart palettes with Windows Light and Dark themes.
/// </summary>
/// <remarks>
/// <c>static class</c> means this class holds application-wide state and helper methods without needing <c>new ThemePaletteManager()</c>.
/// </remarks>
public static class ThemePaletteManager
{
    /// <summary>Reference to the running WPF <see cref="Application"/> whose <c>Resources</c> dictionary is updated.</summary>
    private static Application? _app;

    /// <summary>Tracks whether <see cref="SystemEvents.UserPreferenceChanged"/> has been subscribed to.</summary>
    private static bool _initialized;

    /// <summary>
    /// Gets whether the currently applied palette is Light (<c>true</c>) or Dark (<c>false</c>).
    /// <c>private set</c> means external code can read this flag, while only <see cref="ThemePaletteManager"/> can change it.
    /// </summary>
    public static bool IsLightTheme { get; private set; }

    /// <summary>
    /// Gets the active <see cref="AppThemePreference"/> (defaults to <see cref="AppThemePreference.System"/>).
    /// </summary>
    public static AppThemePreference CurrentPreference { get; private set; } = AppThemePreference.System;

    /// <summary>
    /// Event raised after a theme palette is applied, passing <c>true</c> for Light or <c>false</c> for Dark.
    /// Subscribers (such as charts or windows) can listen to refresh visuals that are not bound to XAML DynamicResource.
    /// </summary>
    public static event Action<bool>? ThemeApplied;

    /// <summary>
    /// Connects the theme manager to the WPF <see cref="Application"/>, applies the initial theme, and begins listening
    /// for Windows OS theme changes.
    /// </summary>
    /// <param name="app">The running WPF <see cref="Application"/> instance.</param>
    public static void Initialize(Application app)
    {
        // Validate the Application reference before storing it.
        ArgumentNullException.ThrowIfNull(app);
        _app = app;

        // Mirror WPF's initial Application.ThemeMode into our AppThemePreference enum using nested ternary expressions (? :).
        CurrentPreference = app.ThemeMode == ThemeMode.Light
            ? AppThemePreference.Light
            : app.ThemeMode == ThemeMode.Dark
                ? AppThemePreference.Dark
                : AppThemePreference.System;

        // Populate all custom brush keys in app.Resources and update chart rendering colors immediately.
        ApplyCurrentTheme();

        // Subscribe to Windows system preference changes only once to avoid duplicate event handlers.
        if (!_initialized)
        {
            _initialized = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
    }

    /// <summary>
    /// Unsubscribes from Windows system events and releases the <see cref="Application"/> reference on app shutdown.
    /// </summary>
    public static void Shutdown()
    {
        // Guard against calling Shutdown before Initialize or calling it twice.
        if (!_initialized) return;
        _initialized = false;
        // Always unsubscribe from static OS events (SystemEvents) so the process exits cleanly without leaks.
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _app = null;
    }

    /// <summary>
    /// Switches the application to Light, Dark, or System-following theme mode and reapplies all palette brushes.
    /// </summary>
    /// <param name="preference">The desired <see cref="AppThemePreference"/>.</param>
    public static void SetThemePreference(AppThemePreference preference)
    {
        CurrentPreference = preference;
        // If Initialize has not run yet (e.g., in unit tests), store the preference and exit safely.
        if (_app is null)
            return;

        // Map our enum to WPF 9's ThemeMode property using a C# switch expression ('_' is the default/catch-all arm).
        _app.ThemeMode = preference switch
        {
            AppThemePreference.Light => ThemeMode.Light,
            AppThemePreference.Dark => ThemeMode.Dark,
            _ => ThemeMode.System
        };

        // Recompute IsLightTheme and push the matching colors into XAML resources and D3D11 charts.
        ApplyCurrentTheme();
    }

    /// <summary>
    /// Detects the active Light/Dark state and applies matching brushes to WPF resources and Direct3D chart resources.
    /// </summary>
    public static void ApplyCurrentTheme()
    {
        // Nothing to update if Initialize hasn't attached an Application yet.
        if (_app is null) return;

        // Determine whether Light or Dark colors should be used right now.
        bool isLight = DetectIsLightTheme(_app);
        IsLightTheme = isLight;

        // Update WPF DynamicResource brushes, update Vortice D3D11 chart palette, and notify any listeners.
        ApplyResources(_app.Resources, isLight);
        RenderResource.Instance.ApplyTheme(isLight);
        ThemeApplied?.Invoke(isLight);
    }

    /// <summary>
    /// Determines whether Light theme is active based on <see cref="Application.ThemeMode"/> or the Windows Registry.
    /// </summary>
    /// <param name="app">The WPF application whose <see cref="Application.ThemeMode"/> is inspected.</param>
    /// <returns><c>true</c> for Light theme; <c>false</c> for Dark theme.</returns>
    public static bool DetectIsLightTheme(Application app)
    {
        // Explicit WPF ThemeMode overrides the Windows OS setting.
        if (app.ThemeMode == ThemeMode.Light)
            return true;
        if (app.ThemeMode == ThemeMode.Dark)
            return false;

        // When ThemeMode is System/None, read Windows' Personalize registry key for the current user.
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                writable: false);
            // AppsUseLightTheme == 1 means Light mode; 0 means Dark mode.
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value != 0;
        }
        catch
        {
            // Fall back to Dark if registry lookup is unavailable
        }

        return false;
    }

    /// <summary>
    /// Windows event callback fired when the user changes system appearance settings (such as Dark/Light mode).
    /// </summary>
    /// <param name="sender">Event source (unused).</param>
    /// <param name="e">Describes which category of Windows preference changed.</param>
    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        // Ignore unrelated OS events (such as mouse or keyboard settings); only react to General or Color changes.
        if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color)
            return;

        // Capture _app in a local variable for thread safety before checking for null.
        var app = _app;
        if (app is null) return;

        // SystemEvents fires on a background thread, so marshal ApplyCurrentTheme onto the WPF UI thread via Dispatcher.
        app.Dispatcher.BeginInvoke(ApplyCurrentTheme);
    }

    /// <summary>
    /// Writes all named <see cref="SolidColorBrush"/> entries for Light or Dark mode into the application's <see cref="ResourceDictionary"/>.
    /// </summary>
    /// <param name="resources">Target WPF <see cref="ResourceDictionary"/> referenced via <c>{DynamicResource ...}</c> in XAML.</param>
    /// <param name="isLight"><c>true</c> to apply Light palette RGB values; <c>false</c> for Dark palette RGB values.</param>
    private static void ApplyResources(ResourceDictionary resources, bool isLight)
    {
        if (isLight)
        {
            // Light theme palette: dark text on crisp white/tinted surfaces.
            SetBrush(resources, "LiveValueBrush", 0x16, 0x19, 0x1F);
            SetBrush(resources, "MutedLabelBrush", 0x5A, 0x62, 0x70);
            SetBrush(resources, "LiveSyncDotBrush", 0x05, 0x96, 0x69);
            SetBrush(resources, "BusySyncDotBrush", 0xD9, 0x77, 0x06);
            SetBrush(resources, "ErrorAccentBrush", 0xDC, 0x26, 0x26);

            // Card and container backgrounds/borders for Light mode.
            SetBrush(resources, "CardSurfaceBrush", 0xFF, 0xFF, 0xFF);
            SetBrush(resources, "CardBorderBrush", 0xE2, 0xE6, 0xEE);
            SetBrush(resources, "CardHoverSurfaceBrush", 0xF3, 0xF6, 0xFA);
            SetBrush(resources, "AccentSoftSurfaceBrush", 0xE6, 0xF2, 0xFD);

            // Metric KPI accent and soft tint colors for Temperature, Humidity, and Dataset cards.
            SetBrush(resources, "TemperatureAccentBrush", 0x02, 0x84, 0xC7);
            SetBrush(resources, "TemperatureTintBrush", 0xE8, 0xF5, 0xFD);
            SetBrush(resources, "HumidityAccentBrush", 0x05, 0x96, 0x69);
            SetBrush(resources, "HumidityTintBrush", 0xE6, 0xF8, 0xF1);
            SetBrush(resources, "DatasetAccentBrush", 0x7C, 0x3A, 0xED);
            SetBrush(resources, "DatasetTintBrush", 0xF1, 0xEB, 0xFE);

            // Sample/demo mode pill badge colors.
            SetBrush(resources, "DemoBadgeSurfaceBrush", 0xEE, 0xF2, 0xFF);
            SetBrush(resources, "DemoBadgeBorderBrush", 0xC7, 0xD2, 0xFE);
            SetBrush(resources, "DemoBadgeForegroundBrush", 0x43, 0x38, 0xCA);

            // RSSI signal-strength indicator colors (strong green, medium amber, weak red).
            SetBrush(resources, "SignalStrongBrush", 0x05, 0x96, 0x69);
            SetBrush(resources, "SignalMediumBrush", 0xD9, 0x77, 0x06);
            SetBrush(resources, "SignalWeakBrush", 0xDC, 0x26, 0x26);

            // Keyboard shortcut hint badge colors.
            SetBrush(resources, "KbdSurfaceBrush", 0xF1, 0xF4, 0xF8);
            SetBrush(resources, "KbdBorderBrush", 0xD1, 0xD8, 0xE3);

            // Semantic alert banner colors (Error, Warning, Info).
            SetBrush(resources, "ErrorSurfaceBrush", 0xFE, 0xF2, 0xF2);
            SetBrush(resources, "ErrorBorderBrush", 0xFE, 0xCA, 0xCA);
            SetBrush(resources, "WarningSurfaceBrush", 0xFF, 0xFB, 0xEB);
            SetBrush(resources, "WarningBorderBrush", 0xFD, 0xE6, 0x8A);
            SetBrush(resources, "InfoSurfaceBrush", 0xEF, 0xF6, 0xFF);
            SetBrush(resources, "InfoBorderBrush", 0xBF, 0xDB, 0xFE);

            // EnOcean direction pill colors (RX = received, TX = transmitted).
            SetBrush(resources, "RxBadgeBackgroundBrush", 0xD1, 0xFA, 0xE5);
            SetBrush(resources, "RxBadgeForegroundBrush", 0x06, 0x5F, 0x46);
            SetBrush(resources, "TxBadgeBackgroundBrush", 0xFE, 0xF3, 0xC7);
            SetBrush(resources, "TxBadgeForegroundBrush", 0x92, 0x40, 0x0E);
        }
        else
        {
            // Dark theme palette: bright text and luminous accents on deep charcoal surfaces.
            SetBrush(resources, "LiveValueBrush", 0xF3, 0xF4, 0xF6);
            SetBrush(resources, "MutedLabelBrush", 0x92, 0x9A, 0xA6);
            SetBrush(resources, "LiveSyncDotBrush", 0x34, 0xD3, 0x99);
            SetBrush(resources, "BusySyncDotBrush", 0xFB, 0xBF, 0x24);
            SetBrush(resources, "ErrorAccentBrush", 0xF8, 0x71, 0x71);

            // Card and container backgrounds/borders for Dark mode.
            SetBrush(resources, "CardSurfaceBrush", 0x1E, 0x22, 0x2A);
            SetBrush(resources, "CardBorderBrush", 0x2D, 0x33, 0x3F);
            SetBrush(resources, "CardHoverSurfaceBrush", 0x25, 0x2A, 0x34);
            SetBrush(resources, "AccentSoftSurfaceBrush", 0x18, 0x2B, 0x44);

            // Metric KPI accent and dark tint colors.
            SetBrush(resources, "TemperatureAccentBrush", 0x38, 0xBD, 0xF8);
            SetBrush(resources, "TemperatureTintBrush", 0x16, 0x28, 0x3A);
            SetBrush(resources, "HumidityAccentBrush", 0x34, 0xD3, 0x99);
            SetBrush(resources, "HumidityTintBrush", 0x15, 0x2C, 0x25);
            SetBrush(resources, "DatasetAccentBrush", 0xA7, 0x8B, 0xFA);
            SetBrush(resources, "DatasetTintBrush", 0x23, 0x1E, 0x38);

            // Sample/demo mode pill badge colors for Dark mode.
            SetBrush(resources, "DemoBadgeSurfaceBrush", 0x22, 0x21, 0x42);
            SetBrush(resources, "DemoBadgeBorderBrush", 0x43, 0x38, 0xCA);
            SetBrush(resources, "DemoBadgeForegroundBrush", 0xC7, 0xD2, 0xFE);

            // RSSI signal-strength colors for Dark mode.
            SetBrush(resources, "SignalStrongBrush", 0x34, 0xD3, 0x99);
            SetBrush(resources, "SignalMediumBrush", 0xFB, 0xBF, 0x24);
            SetBrush(resources, "SignalWeakBrush", 0xF8, 0x71, 0x71);

            // Keyboard shortcut badge colors for Dark mode.
            SetBrush(resources, "KbdSurfaceBrush", 0x26, 0x2B, 0x35);
            SetBrush(resources, "KbdBorderBrush", 0x3A, 0x41, 0x50);

            // Semantic alert banner colors for Dark mode.
            SetBrush(resources, "ErrorSurfaceBrush", 0x2C, 0x1A, 0x1D);
            SetBrush(resources, "ErrorBorderBrush", 0x5C, 0x28, 0x30);
            SetBrush(resources, "WarningSurfaceBrush", 0x2C, 0x24, 0x16);
            SetBrush(resources, "WarningBorderBrush", 0x5C, 0x4A, 0x22);
            SetBrush(resources, "InfoSurfaceBrush", 0x17, 0x26, 0x38);
            SetBrush(resources, "InfoBorderBrush", 0x27, 0x46, 0x6B);

            // EnOcean RX/TX pill colors for Dark mode.
            SetBrush(resources, "RxBadgeBackgroundBrush", 0x1E, 0x3A, 0x2F);
            SetBrush(resources, "RxBadgeForegroundBrush", 0x6E, 0xE7, 0xB7);
            SetBrush(resources, "TxBadgeBackgroundBrush", 0x42, 0x2E, 0x14);
            SetBrush(resources, "TxBadgeForegroundBrush", 0xFC, 0xD3, 0x4D);
        }
    }

    /// <summary>
    /// Creates an immutable (frozen) <see cref="SolidColorBrush"/> from RGB bytes and stores it under <paramref name="key"/>.
    /// </summary>
    /// <param name="resources">Target WPF <see cref="ResourceDictionary"/>.</param>
    /// <param name="key">Resource key referenced by XAML <c>DynamicResource</c> bindings.</param>
    /// <param name="r">Red channel (0–255).</param>
    /// <param name="g">Green channel (0–255).</param>
    /// <param name="b">Blue channel (0–255).</param>
    private static void SetBrush(ResourceDictionary resources, string key, byte r, byte g, byte b)
    {
        // Construct the brush from 8-bit RGB channels (0x00..0xFF).
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        // Freeze() makes the WPF brush immutable so it renders faster and can be shared safely across threads.
        brush.Freeze();
        // Assign or overwrite the key in Application.Resources so DynamicResource bindings update automatically.
        resources[key] = brush;
    }
}
